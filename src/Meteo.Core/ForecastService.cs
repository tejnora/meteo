using System.Collections.Concurrent;
using Meteo.Core.Dwd;
using Meteo.Core.Export;
using Meteo.Core.Geo;
using Meteo.Core.Model;
using Meteo.Core.Processing;
using Meteo.Core.Storage;
using Meteo.Core.Vector;

namespace Meteo.Core;

/// <summary>
/// Public entry point: downloads/processes forecasts and serves vector layers per day and local hour.
/// Thread-safe for reading; <see cref="UpdateAsync"/> should not run concurrently with itself.
/// </summary>
public sealed class ForecastService : IDisposable
{
    private readonly IForecastStore _store;
    private readonly DwdOpenDataClient _client;
    private readonly LayerBuilder _layers;
    private readonly ConcurrentDictionary<(LayerKind, DateTime), VectorLayer> _cache = new();
    private readonly Lazy<VectorLayer> _relief;
    private readonly Lazy<VectorLayer> _borders = new(GeoResources.Borders);
    private readonly Lazy<Physics.ThermalModel> _thermal;
    private readonly ConcurrentDictionary<DateTime, Physics.ThermalFields> _thermalCache = new();
    private readonly Lazy<Physics.SlopeModel?> _slope = new(() => SlopeTerrain.Default is { } t ? new Physics.SlopeModel(t) : null);
    private readonly ConcurrentDictionary<DateTime, Lazy<Physics.SlopeModel.SlopeHour?>> _slopeCache = new();

    /// <param name="store">Where processed forecasts are kept; default: files in <see cref="ForecastOptions.CacheDirectory"/>.</param>
    public ForecastService(ForecastOptions? options = null, IForecastStore? store = null)
    {
        Options = options ?? new ForecastOptions();
        _store = store ?? new ForecastStore(Options.CacheDirectory);
        _client = new DwdOpenDataClient(Options.MaxParallelDownloads);
        _layers = new LayerBuilder(Options.Grid);
        _relief = new Lazy<VectorLayer>(() => GeoResources.Relief(Options.Grid));
        _thermal = new Lazy<Physics.ThermalModel>(() => new Physics.ThermalModel(Options.Grid, SurfaceData.Default));
    }

    public ForecastOptions Options { get; }
    public ForecastRun? Current { get; private set; }

    /// <summary>Loads the last processed forecast from the disk cache. Returns false if there is none.</summary>
    public bool LoadCached()
    {
        var run = _store.Load();
        if (run is null || run.Grid != Options.Grid) return false;
        SetCurrent(run);
        return true;
    }

    /// <summary>Downloads the latest ICON-D2/ICON-EU runs and processes them.</summary>
    public async Task<ForecastRun> UpdateAsync(IProgress<ForecastProgress>? progress = null, CancellationToken ct = default)
    {
        var builder = new ForecastBuilder(Options, _client, _store);
        var run = await builder.BuildAsync(progress, ct);
        SetCurrent(run);
        return run;
    }

    private void SetCurrent(ForecastRun run)
    {
        Current = run;
        _cache.Clear();
        _thermalCache.Clear();
        _slopeCache.Clear();
        HasSlope = run.Hours.Any(SlopeSite.HasData);
    }

    /// <summary>The forecast contains the ridge forecast (ICON-D2 hours with the slope window).</summary>
    public bool HasSlope { get; private set; }

    /// <summary>Local dates with at least one forecast hour.</summary>
    public IReadOnlyList<DateOnly> AvailableDays =>
        Current?.Hours.Select(h => DateOnly.FromDateTime(ToLocal(h.ValidUtc))).Distinct().OrderBy(d => d).ToList()
        ?? (IReadOnlyList<DateOnly>)Array.Empty<DateOnly>();

    /// <summary>Local hours available for a date.</summary>
    public IReadOnlyList<int> GetHours(DateOnly day) =>
        Current?.Hours.Select(h => ToLocal(h.ValidUtc)).Where(t => DateOnly.FromDateTime(t) == day).Select(t => t.Hour).OrderBy(h => h).ToList()
        ?? (IReadOnlyList<int>)Array.Empty<int>();

    public ForecastHour? GetHour(DateOnly day, int localHour) =>
        Current?.Hours.FirstOrDefault(h => { var t = ToLocal(h.ValidUtc); return DateOnly.FromDateTime(t) == day && t.Hour == localHour; });

    /// <summary>Wind layers available: 10 m above ground (height 0) and the configured heights AMSL.</summary>
    public IReadOnlyList<LayerKind> AvailableLayers =>
        new[]
        {
            new LayerKind(LayerType.FlightPlan),
            new LayerKind(LayerType.ThermalStrength), new LayerKind(LayerType.ThermalCeiling), new LayerKind(LayerType.ThermalEnd),
            new LayerKind(LayerType.Overdevelopment), new LayerKind(LayerType.Spreading),
            new LayerKind(LayerType.Lee), new LayerKind(LayerType.Convergence),
        }
        // the ridge forecast right after the thermals
        .Concat(HasSlope && _slope.Value != null ? SlopeSite.Heights.Select(LayerKind.Slope) : [])
        .Concat(new[]
        {
            new LayerKind(LayerType.SolarRadiation), new LayerKind(LayerType.SolarDaily),
            LayerKind.CloudTotal, LayerKind.CloudBase, LayerKind.CloudLow, LayerKind.CloudMid, LayerKind.CloudHigh, LayerKind.Showers, LayerKind.PrecipPast, LayerKind.SoilMoisture, LayerKind.Temperature2m, LayerKind.Wind(0),
        })
        .Concat((Current?.WindHeights ?? Options.WindHeights).Select(LayerKind.Wind))
        .ToList();

    public VectorLayer? GetLayer(LayerKind kind, DateOnly day, int localHour)
    {
        if (kind.IsDaily)
        {
            var hours = GetHours(day);
            if (hours.Count == 0) return null;
            var key = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            return _cache.GetOrAdd((kind, key), _ =>
            {
                if (kind.Type == LayerType.SolarDaily)
                {
                    var kwh = Physics.ThermalModel.DailyEnergy(hours.Select(h => GetThermal(GetHour(day, h)!)));
                    return _layers.BuildSolarDaily(kwh, _thermal.Value.Grid, $"{day:dddd d. M. yyyy} · se započtením oblačnosti a sklonu svahů");
                }
                var end = Physics.ThermalModel.ThermalEnd(hours.Select(h => (h, GetThermal(GetHour(day, h)!))));
                return _layers.BuildThermalEnd(end, _thermal.Value.Grid, $"{day:dddd d. M. yyyy} · W* ≥ 1 m/s, bez bouřek v modelu");
            });
        }

        var hour = GetHour(day, localHour);
        if (hour is null) return null;
        return _cache.GetOrAdd((kind, hour.ValidUtc), _ =>
        {
            var local = ToLocal(hour.ValidUtc);
            var subtitle = $"{local:dddd d. M. yyyy HH:mm} · {hour.Model} běh {hour.RunUtc:dd.MM. HH} UTC";
            if ((hour.ValidUtc - hour.RunUtc).TotalHours > IconModel.IconEu.MaxHourlyLead) subtitle += " · krok 3 h (srážky a záření = průměr 3 h)";
            if (kind.Type == LayerType.Slope)
            {
                var sh = GetSlope(hour);
                return _layers.BuildSlope(sh, sh?.Slice(kind.Height), _slope.Value!, kind.Height,
                    subtitle + (sh is null ? "" : $" · vítr u hřebene {WindText(sh.URef, sh.VRef)}, N² {sh.N2 * 1e4:0.0}·10⁻⁴ s⁻²"));
            }
            if (kind.Type == LayerType.FlightPlan)
                return _layers.BuildFlightPlan(GetThermal(hour), _thermal.Value.Surface.Elevation, subtitle + " · 1 km",
                    hour, Current?.WindHeights ?? Options.WindHeights);
            if (kind.IsThermal) return _layers.BuildThermal(kind, GetThermal(hour), subtitle + " · 1 km");
            return _layers.Build(kind, hour, subtitle);
        });
    }

    /// <summary>Thermal diagnostics of an hour on the 1 km grid (cached for recent hours).</summary>
    public Physics.ThermalFields GetThermal(ForecastHour hour)
    {
        if (_thermalCache.TryGetValue(hour.ValidUtc, out var f)) return f;
        f = _thermal.Value.Compute(hour, Current?.WindHeights ?? Options.WindHeights, Current?.DetailWindow);
        if (_thermalCache.Count > 24)
            foreach (var old in _thermalCache.Keys.OrderBy(k => Math.Abs((k - hour.ValidUtc).TotalHours)).Skip(12).ToList())
                _thermalCache.TryRemove(old, out _);
        _thermalCache[hour.ValidUtc] = f;
        return f;
    }

    /// <summary>Ridge forecast of an hour (null for ICON-EU hours or without terrain); cached for recent hours.</summary>
    public Physics.SlopeModel.SlopeHour? GetSlope(ForecastHour hour)
    {
        if (_slope.Value is not { } model || !SlopeSite.HasData(hour)) return null;
        var lazy = _slopeCache.GetOrAdd(hour.ValidUtc, _ => new Lazy<Physics.SlopeModel.SlopeHour?>(() =>
            model.Compute(hour, GetThermal(hour), SurfaceData.Default, Current?.DetailWindow)));
        if (_slopeCache.Count > 16)
            foreach (var old in _slopeCache.Keys.OrderBy(k => Math.Abs((k - hour.ValidUtc).TotalHours)).Skip(8).ToList())
                _slopeCache.TryRemove(old, out _);
        return lazy.Value;
    }

    private static string WindText(double u, double v)
    {
        var a = new WindArrow(0, 0, u, v);
        return $"{a.SpeedKmh:0} km/h z {Math.Round(a.FromDirection / 10) * 10 % 360:000}°";
    }

    private string? DescribeSlope(LayerKind kind, DateOnly day, int localHour, double x, double y)
    {
        if (_slope.Value is not { } model || GetHour(day, localHour) is not { } hour) return null;
        var t = model.Terrain;
        int k = t.IndexOf(x, y);
        if (k < 0) return null;
        string terrain = $"terén {t.Elevation[k]:0} m";
        if (GetSlope(hour) is not { } sh) return $"svah jen z ICON-D2 · {terrain}";
        var slice = sh.Slice(kind.Height);
        if (!float.IsFinite(slice.Lift[k])) return $"pod terénem · {terrain}";
        float w = slice.Lift[k];
        var parts = new List<string>
        {
            w >= 0.3f ? $"stoupání {w:0.0} m/s" : w <= -0.3f ? $"klesání {-w:0.0} m/s" : "bez stoupání",
            WindText(slice.U[k], slice.V[k]),
        };
        if (slice.Disruption[k] >= 0.5f) parts.Add("termika rozbíjí svah");
        else if (slice.Disruption[k] >= 0.2f) parts.Add("svah + termika");
        else if (w >= 0.3f) parts.Add("laminární svah");
        if (float.IsFinite(sh.WStar[k]) && sh.WStar[k] >= 0.5f) parts.Add($"W* {sh.WStar[k]:0.0} m/s");
        if (sh.Anabatic[k] >= 0.3f) parts.Add($"svahový vánek od slunce {sh.Anabatic[k]:0.0} m/s");
        if (sh.Shower is { } r && r[k] >= 0.1f) parts.Add(sh.Thunder is { } th && th[k] >= 0.5f ? "BOUŘKA" : $"přeháňky {r[k]:0.0} mm/h");
        parts.Add(terrain);
        return string.Join(" · ", parts);
    }

    /// <summary>Human readable value of a layer at a map point (UTM metres), e.g. "BKN 70 %" or "25 km/h z 270°".</summary>
    public string? DescribePoint(LayerKind kind, DateOnly day, int localHour, double x, double y)
    {
        if (kind.IsThermal) return DescribeThermal(kind, day, localHour, x, y);
        if (kind.Type == LayerType.Slope) return DescribeSlope(kind, day, localHour, x, y);
        var hour = GetHour(day, localHour);
        var g = Options.Grid;
        int i = (int)Math.Floor((x - g.X0) / g.CellSize), j = (int)Math.Floor((y - g.Y0) / g.CellSize);
        if (hour is null || i < 0 || j < 0 || i >= g.Nx || j >= g.Ny) return null;
        int k = j * g.Nx + i;

        string? Field(string name, Func<float, string> fmt)
        {
            var f = hour.Get(name);
            return f is null || !float.IsFinite(f[k]) ? null : fmt(f[k]);
        }

        // base of the cloud ≥ 5/8 above the model terrain and above sea level
        string? Base()
        {
            if (Vector.LayerBuilder.CloudBaseAboveGround(hour) is not { } agl || !float.IsFinite(agl[k])) return null;
            var amsl = hour.Get(FieldNames.Ceiling)![k];
            return agl[k] < 1 ? $"základna oblačnosti na zemi (v oblacích / mlha, {amsl:0} m n. m.)" : $"základna oblačnosti {agl[k]:0} m nad terénem ({amsl:0} m n. m.)";
        }

        switch (kind.Type)
        {
            case LayerType.CloudLow:
            {
                var low = Field(FieldNames.CloudLow, v => $"{v:0} %");
                return low is null || Base() is not { } b ? low : $"{low} · {b}";
            }
            case LayerType.CloudBase:
                return Vector.LayerBuilder.CloudBaseAboveGround(hour) is null ? null : Base() ?? "oblačnost pod 5/8 (bez souvislé základny)";
            case LayerType.CloudMid: return Field(FieldNames.CloudMid, v => $"{v:0} %");
            case LayerType.CloudHigh: return Field(FieldNames.CloudHigh, v => $"{v:0} %");
            case LayerType.CloudTotal:
            {
                if (Vector.LayerBuilder.TotalCloud(hour) is not { } total || !float.IsFinite(total[k])) return null;
                var parts = new[] { ("nízká", FieldNames.CloudLow), ("střední", FieldNames.CloudMid), ("vysoká", FieldNames.CloudHigh) }
                    .Select(p => Field(p.Item2, v => $"{p.Item1} {v:0} %")).Where(p => p != null);
                return $"celkem {total[k]:0} % ({string.Join(", ", parts)})";
            }
            case LayerType.Temperature2m: return Field(FieldNames.Temperature2m, v => $"{v:0.0} °C");
            case LayerType.PrecipPast:
            {
                var p24 = Field(FieldNames.Precip24h, v => $"za 24 h {v:0.0} mm");
                var p48 = Field(FieldNames.Precip48h, v => $"za 48 h {v:0.0} mm");
                return p24 is null && p48 is null ? null : $"srážky {p24}, {p48}";
            }
            case LayerType.SoilMoisture:
                return Field(FieldNames.SoilMoisture, v => $"vlhkost půdy {v * 100:0} % polní kapacity" +
                    (v >= 1 ? " – mokrá, slunce nejdřív odpařuje" : v >= 0.7 ? " – vlhká" : v >= 0.4 ? "" : " – suchá"));
            case LayerType.Showers:
            {
                var all = Field(FieldNames.Precip, v => $"srážky {v:0.0} mm/h");
                if (all is null) return null;
                var shower = hour.Get(FieldNames.ShowerPrecip) is { } s && s[k] >= 0.05f ? " (přeháňky)" : "";
                var th = hour.Get(FieldNames.Thunder) is { } t && t[k] > 0 ? ", bouřka" : "";
                return $"{all}{shower}{th}";
            }
            case LayerType.Wind:
            {
                var u = hour.Get(kind.Height == 0 ? FieldNames.WindU10 : FieldNames.WindU(kind.Height));
                var v = hour.Get(kind.Height == 0 ? FieldNames.WindV10 : FieldNames.WindV(kind.Height));
                if (u is null || v is null) return null;
                if (!float.IsFinite(u[k])) return "pod terénem";
                var a = new WindArrow(x, y, u[k], v[k]);
                // Direction is relative to map (UTM grid) north; differs from true north by < 3° over CZ.
                return $"{a.SpeedKmh:0} km/h z {Math.Round(a.FromDirection / 10) * 10 % 360:000}°";
            }
            default: return null;
        }
    }

    private string? DescribeThermal(LayerKind kind, DateOnly day, int localHour, double x, double y)
    {
        var tg = _thermal.Value.Grid;
        int i = (int)Math.Floor((x - tg.X0) / tg.CellSize), j = (int)Math.Floor((y - tg.Y0) / tg.CellSize);
        if (i < 0 || j < 0 || i >= tg.Nx || j >= tg.Ny) return null;
        int k = j * tg.Nx + i;
        var surf = _thermal.Value.Surface;
        string terrain = $"terén {surf.Elevation[k]:0} m";

        if (kind.IsDaily)
        {
            var hours = GetHours(day);
            if (kind.Type == LayerType.SolarDaily)
            {
                var kwh = Physics.ThermalModel.DailyEnergy(hours.Select(h => GetThermal(GetHour(day, h)!)));
                return kwh.Length > k && float.IsFinite(kwh[k]) ? $"{kwh[k]:0.00} kWh/m² za 07–19 h · {terrain}" : null;
            }
            var end = Physics.ThermalModel.ThermalEnd(hours.Select(h => (h, GetThermal(GetHour(day, h)!))));
            return end.Length > k && float.IsFinite(end[k]) ? $"termika do {end[k]:0}:00 · {terrain}" : $"bez použitelné termiky · {terrain}";
        }

        var hour = GetHour(day, localHour);
        if (hour is null) return null;
        var f = GetThermal(hour);
        string ceil = float.IsFinite(f.Ceiling[k])
            ? (float.IsFinite(f.CloudBase[k]) ? $"Cu základna {f.CloudBase[k]:0} m" : $"bezoblačná do {f.Ceiling[k]:0} m")
            : "bez termiky";
        string common = $"W* {f.WStar[k]:0.0} m/s · {ceil} · {terrain}";
        return kind.Type switch
        {
            LayerType.FlightPlan => DescribePlan(f, k, x, y, surf.Elevation[k], common) + PlanWind(hour, f, k, x, y, surf.Elevation[k]),
            LayerType.Overdevelopment => $"přerůstání {f.Overdevelopment[k] * 100:0} % · {common}",
            LayerType.Spreading => $"rozlití {f.Spreading[k] * 100:0} % · {common}",
            LayerType.Lee => $"závětří {f.Lee[k] * 100:0} % · {common}",
            LayerType.Convergence => ConvergenceAt(f, x, y) + " · " + common,
            LayerType.SolarRadiation => $"{f.Radiation[k]:0} W/m² na terén" + (f.StepHours > 1 ? $" (průměr {f.StepHours} h)" : "") +
                                        $" · sklon {Math.Acos(Math.Clamp(surf.NormalU[k], -1, 1)) * 180 / Math.PI:0}° · {terrain}",
            _ => $"{common} · tok tepla {f.HeatFlux[k]:0} W/m²",
        };
    }

    /// <summary>" · vítr ve 2/3 termiky (1450 m) 20 km/h z 270°" of the planning view.</summary>
    private string PlanWind(ForecastHour hour, Physics.ThermalFields f, int k, double x, double y, float elevation)
    {
        var g = Options.Grid;
        int i = (int)Math.Floor((x - g.X0) / g.CellSize), j = (int)Math.Floor((y - g.Y0) / g.CellSize);
        if (i < 0 || j < 0 || i >= g.Nx || j >= g.Ny || !float.IsFinite(elevation)) return "";
        float z = LayerBuilder.PlanWindHeight(f, k, elevation);
        return LayerBuilder.WindAt(hour, Current?.WindHeights ?? Options.WindHeights, j * g.Nx + i, z) is { } w
            ? $" · vítr ve 2/3 termiky ({Math.Round(z / 50) * 50:0} m) {WindText(w.U, w.V)}"
            : "";
    }

    private static string DescribePlan(Physics.ThermalFields f, int k, double x, double y, float elev, string common)
    {
        float q = LayerBuilder.FlightQualityAt(f, k, elev);
        string quality = q >= 2.2f ? "výborná termika" : q >= 1.6f ? "dobrá termika" : q >= 1.0f ? "slabá termika" : "bez použitelné termiky";
        var parts = new List<string> { quality };
        if (q >= 1.0f) parts.Add($"stoupání ~{LayerBuilder.ExpectedClimb(q):0.0} m/s");
        parts.Add(common);
        if (f.CumulusCover.Length > k && float.IsFinite(f.CloudBase[k]))
        {
            float cc = f.CumulusCover[k];
            parts.Add($"Cu {(cc < 0.2f ? "málo" : cc < 0.4f ? "rozptýleně" : "hodně")} (~{Math.Round(cc * 8):0}/8)");
        }
        if (f.Spreading[k] >= 0.3f) parts.Add($"rozlití {f.Spreading[k] * 100:0} %");
        if (f.Storm.Length > k && f.Storm[k] >= 0.35f) parts.Add(f.Storm[k] >= 0.85f ? "BOUŘKY v modelu" : "přeháňky v modelu");
        if (f.Overdevelopment[k] >= 0.3f) parts.Add($"přerůstání {f.Overdevelopment[k] * 100:0} %");
        if (f.Lee[k] >= 0.25f) parts.Add($"závětří {f.Lee[k] * 100:0} %");
        if (ConvergenceAt(f, x, y) is { Length: > 0 } c && f.Convergence[CoarseIndex(f, x, y)] >= 0.5e-4f) parts.Add(c);
        return string.Join(" · ", parts);
    }

    private static int CoarseIndex(Physics.ThermalFields f, double x, double y)
    {
        var g = f.CoarseGrid;
        int i = Math.Clamp((int)Math.Floor((x - g.X0) / g.CellSize), 0, g.Nx - 1), j = Math.Clamp((int)Math.Floor((y - g.Y0) / g.CellSize), 0, g.Ny - 1);
        return j * g.Nx + i;
    }

    private static string ConvergenceAt(Physics.ThermalFields f, double x, double y)
    {
        var g = f.CoarseGrid;
        int i = (int)Math.Floor((x - g.X0) / g.CellSize), j = (int)Math.Floor((y - g.Y0) / g.CellSize);
        if (i < 0 || j < 0 || i >= g.Nx || j >= g.Ny) return "";
        float c = f.Convergence[j * g.Nx + i];
        return float.IsFinite(c) ? $"konvergence {c * 1e4:0.0}·10⁻⁴/s" : "";
    }

    /// <summary>
    /// Meteogram of a point (WGS84) for a local day: the vertical profile of its 5 km cell (when the point was among
    /// <see cref="ForecastOptions.ProfilePoints"/> at the last update), surface values of that cell and the thermals of its
    /// 1 km cell. Null when the point is outside the grid or the day has no forecast.
    /// </summary>
    public IReadOnlyList<MeteogramHour>? GetMeteogram(double lat, double lon, DateOnly day)
    {
        var g = Options.Grid;
        var (x, y) = UtmProjection.Zone33.Forward(lon, lat);
        int i = (int)Math.Floor((x - g.X0) / g.CellSize), j = (int)Math.Floor((y - g.Y0) / g.CellSize);
        var hours = GetHours(day);
        if (i < 0 || j < 0 || i >= g.Nx || j >= g.Ny || hours.Count == 0) return null;
        int k = j * g.Nx + i;
        var tg = _thermal.Value.Grid;
        int ti = (int)Math.Floor((x - tg.X0) / tg.CellSize), tj = (int)Math.Floor((y - tg.Y0) / tg.CellSize);
        int tk = ti >= 0 && tj >= 0 && ti < tg.Nx && tj < tg.Ny ? tj * tg.Nx + ti : -1;

        var res = new List<MeteogramHour>();
        foreach (var h in hours)
        {
            var hour = GetHour(day, h)!;
            float F(string name) => hour.Get(name) is { } f && f.Length == g.Nx * g.Ny ? f[k] : float.NaN;
            var mh = new MeteogramHour
            {
                ValidUtc = hour.ValidUtc, LocalHour = h, Model = hour.Model, RunUtc = hour.RunUtc,
                ModelTerrain = F(FieldNames.ModelTerrain), Levels = MeteogramProfile.Read(hour, k) ?? [],
                Temperature2m = F(FieldNames.Temperature2m), Dewpoint2m = F(FieldNames.Dewpoint2m),
                Precip = F(FieldNames.Precip), Shower = F(FieldNames.ShowerPrecip), Thunder = F(FieldNames.Thunder),
                CloudLow = F(FieldNames.CloudLow), CloudMid = F(FieldNames.CloudMid), CloudHigh = F(FieldNames.CloudHigh),
                Wind10U = F(FieldNames.WindU10), Wind10V = F(FieldNames.WindV10),
            };
            if (tk >= 0)
            {
                var t = GetThermal(hour);
                float elev = _thermal.Value.Surface.Elevation[tk];
                float q = LayerBuilder.FlightQualityAt(t, tk, elev);
                float At(float[] a) => a.Length > tk ? a[tk] : float.NaN;
                mh = mh with
                {
                    WStar = t.WStar[tk], ThermalTop = t.Top[tk], CloudBase = t.CloudBase[tk], Ceiling = t.Ceiling[tk],
                    CumulusCover = At(t.CumulusCover), Quality = q, Climb = LayerBuilder.ExpectedClimb(q),
                    Overdevelopment = t.Overdevelopment[tk], Storm = At(t.Storm), Terrain = elev,
                };
            }
            res.Add(mh);
        }
        return res;
    }

    public VectorLayer GetRelief() => _relief.Value;
    public VectorLayer GetBorders() => _borders.Value;

    /// <summary>GeoJSON (WGS84) of a layer for web clients.</summary>
    public static string ToGeoJson(VectorLayer layer, bool indented = false) => GeoJsonExporter.ToGeoJson(layer, true, indented);

    private DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Options.TimeZone);

    public void Dispose() => _client.Dispose();
}
