using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Utilities;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.OverlayNG;
using Meteo.Core.Geo;
using Meteo.Core.Model;
using Meteo.Core.Styling;

namespace Meteo.Core.Vector;

/// <summary>Turns gridded forecast fields into styled vector layers.</summary>
public sealed class LayerBuilder
{
    private readonly GridDefinition _grid;

    public LayerBuilder(GridDefinition grid) => _grid = grid;

    /// <summary>Chaikin iterations applied to contour polygons (0 = raw triangulated contours).</summary>
    public int SmoothingIterations { get; init; } = 2;
    /// <summary>Simplification tolerance in metres.</summary>
    public double SimplifyTolerance { get; init; } = 250;
    /// <summary>Wind arrow spacing in grid cells.</summary>
    public int ArrowStep { get; init; } = 3;

    public VectorLayer Build(LayerKind kind, ForecastHour hour, string subtitle) => kind.Type switch
    {
        LayerType.CloudLow => Clouds(kind, hour.Get(FieldNames.CloudLow), subtitle),
        LayerType.CloudMid => Clouds(kind, hour.Get(FieldNames.CloudMid), subtitle),
        LayerType.CloudHigh => Clouds(kind, hour.Get(FieldNames.CloudHigh), subtitle),
        LayerType.CloudTotal => Clouds(kind, TotalCloud(hour), subtitle),
        LayerType.CloudBase => CloudBase(kind, CloudBaseAboveGround(hour), subtitle),
        LayerType.Showers => Showers(kind, hour, subtitle),
        LayerType.Wind => Wind(kind, hour, subtitle),
        LayerType.Temperature2m => Temperature(kind, hour.Get(FieldNames.Temperature2m), subtitle),
        LayerType.PrecipPast => PrecipPast(kind, hour, subtitle),
        LayerType.SoilMoisture => SoilMoisture(kind, hour.Get(FieldNames.SoilMoisture), subtitle),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>
    /// Total cloud cover (%) from the low, middle and high cloud of the model: the levels overlap at random,
    /// 1 − (1 − L)(1 − M)(1 − H) – as ICON combines cloud layers that are not adjacent. A missing level counts as clear.
    /// </summary>
    public static float[]? TotalCloud(ForecastHour hour)
    {
        float[]?[] levels = [hour.Get(FieldNames.CloudLow), hour.Get(FieldNames.CloudMid), hour.Get(FieldNames.CloudHigh)];
        var any = levels.FirstOrDefault(l => l != null);
        if (any is null) return null;
        var total = new float[any.Length];
        for (int k = 0; k < total.Length; k++)
        {
            double clear = 1;
            bool known = false;
            foreach (var l in levels)
            {
                if (l is null || !float.IsFinite(l[k])) continue;
                known = true;
                clear *= 1 - Math.Clamp(l[k], 0, 100) / 100.0;
            }
            total[k] = known ? (float)(100 * (1 - clear)) : float.NaN;
        }
        return total;
    }

    /// <summary>
    /// Base of the lowest cloud covering more than half of the sky (m above the model terrain, 0 when the terrain reaches
    /// into it); NaN = no such cloud. Null when the forecast was made before the ceiling was downloaded.
    /// </summary>
    public static float[]? CloudBaseAboveGround(ForecastHour hour)
    {
        if (hour.Get(FieldNames.Ceiling) is not { } ceiling || hour.Get(FieldNames.ModelTerrain) is not { } ground || ground.Length != ceiling.Length)
            return null;
        var agl = new float[ceiling.Length];
        for (int k = 0; k < agl.Length; k++)
            agl[k] = float.IsFinite(ceiling[k]) && float.IsFinite(ground[k]) ? Math.Max(0, ceiling[k] - ground[k]) : float.NaN;
        return agl;
    }

    private VectorLayer CloudBase(LayerKind kind, float[]? values, string subtitle)
    {
        var layer = new VectorLayer { Title = kind.DisplayName, Subtitle = subtitle, Opacity = 0.7 };
        if (values != null) AddFilledContours(layer, values, ColorScale.CloudBase);
        else layer.Legend.Add(new LegendItem("#FFFFFF", "chybí data – aktualizujte předpověď"));
        AddLegend(layer, ColorScale.CloudBase);
        layer.Legend.Add(new LegendItem("#FFFFFF", "bez barvy: oblačnost pod 5/8"));
        return layer;
    }

    private VectorLayer Clouds(LayerKind kind, float[]? values, string subtitle)
    {
        var layer = new VectorLayer { Title = kind.DisplayName, Subtitle = subtitle, Opacity = 0.8 };
        if (values != null) AddFilledContours(layer, values, ColorScale.Clouds);
        AddLegend(layer, ColorScale.Clouds);
        return layer;
    }

    private VectorLayer Temperature(LayerKind kind, float[]? values, string subtitle)
    {
        var layer = new VectorLayer { Title = kind.DisplayName, Subtitle = subtitle, Opacity = 0.7 };
        if (values != null) AddFilledContours(layer, values, ColorScale.Temperature);
        else layer.Legend.Add(new LegendItem("#FFFFFF", "chybí data – aktualizujte předpověď"));
        AddLegend(layer, ColorScale.Temperature);
        return layer;
    }

    private VectorLayer Showers(LayerKind kind, ForecastHour hour, string subtitle)
    {
        var layer = new VectorLayer { Title = kind.DisplayName, Subtitle = subtitle, Opacity = 0.85 };
        // colour = all precipitation (in winter it is mostly stratiform rain / snow without showers), hatching = its
        // convective part (showers), outline = thunderstorms
        if (hour.Get(FieldNames.Precip) is { } all) AddFilledContours(layer, all, ColorScale.ShowerRate);
        if (hour.Get(FieldNames.ShowerPrecip) is { } rate)
        {
            var g = Contour(rate, 0.1);
            if (!g.IsEmpty) layer.Polygons.Add(new StyledPolygon(g, null, Value: 0.1, Hatch: ColorScale.ShowerHatch, HatchSpacing: 7));
        }
        var thunder = hour.Get(FieldNames.Thunder);
        if (thunder != null)
        {
            var g = Contour(thunder, 0.1);
            if (!g.IsEmpty) layer.Polygons.Add(new StyledPolygon(g, null, ColorScale.ThunderStroke, 2.5, Dashed: true, Value: 1));
        }
        AddLegend(layer, ColorScale.ShowerRate);
        layer.Legend.Add(new LegendItem(ColorScale.ShowerHatch, "šrafy /// : přeháňky (konvektivní srážky)"));
        layer.Legend.Add(new LegendItem(ColorScale.ThunderStroke, "bouřky (obrys)"));
        return layer;
    }

    private VectorLayer PrecipPast(LayerKind kind, ForecastHour hour, string subtitle)
    {
        var missing = hour.Get(FieldNames.PrecipPastMissing) is { Length: 2 } m ? (int)m[1] : 0;
        if (missing > 0) subtitle += $" · neúplné: chybí {missing} h (server tehdy neběžel)";
        var layer = new VectorLayer { Title = kind.DisplayName, Subtitle = subtitle, Opacity = 0.75 };
        if (hour.Get(FieldNames.Precip48h) is { } values) AddFilledContours(layer, values, ColorScale.PrecipSum);
        else layer.Legend.Add(new LegendItem("#FFFFFF", "chybí data – aktualizujte předpověď"));
        AddLegend(layer, ColorScale.PrecipSum);
        return layer;
    }

    private VectorLayer SoilMoisture(LayerKind kind, float[]? values, string subtitle)
    {
        var layer = new VectorLayer { Title = kind.DisplayName, Subtitle = subtitle, Opacity = 0.7 };
        if (values != null) AddFilledContours(layer, values, ColorScale.SoilMoisture);
        else layer.Legend.Add(new LegendItem("#FFFFFF", "chybí data – aktualizujte předpověď"));
        AddLegend(layer, ColorScale.SoilMoisture);
        return layer;
    }

    private VectorLayer Wind(LayerKind kind, ForecastHour hour, string subtitle)
    {
        var layer = new VectorLayer { Title = kind.DisplayName, Subtitle = subtitle, Opacity = 0.75 };
        var u = hour.Get(kind.Height == 0 ? FieldNames.WindU10 : FieldNames.WindU(kind.Height));
        var v = hour.Get(kind.Height == 0 ? FieldNames.WindV10 : FieldNames.WindV(kind.Height));
        if (u == null || v == null) return layer;

        var speed = new float[u.Length];
        for (int k = 0; k < speed.Length; k++) speed[k] = (float)(Math.Sqrt(u[k] * u[k] + v[k] * v[k]) * 3.6);
        AddFilledContours(layer, speed, ColorScale.WindSpeed);

        int off = ArrowStep / 2;
        for (int j = off; j < _grid.Ny; j += ArrowStep)
            for (int i = off; i < _grid.Nx; i += ArrowStep)
            {
                int k = j * _grid.Nx + i;
                if (float.IsFinite(u[k]) && float.IsFinite(v[k]))
                    layer.Arrows.Add(new WindArrow(_grid.CenterX(i), _grid.CenterY(j), u[k], v[k]));
            }
        AddLegend(layer, ColorScale.WindSpeed);
        return layer;
    }

    // ---------------------------------------------------------------------------------------------

    private void AddFilledContours(VectorLayer layer, float[] values, ColorScale scale, GridDefinition? grid = null)
    {
        for (int l = 0; l < scale.Levels.Length; l++)
        {
            var g = Contour(values, scale.Levels[l], grid);
            if (!g.IsEmpty) layer.Polygons.Add(new StyledPolygon(g, scale.Colors[l], Value: scale.Levels[l]));
        }
    }

    private Geometry Contour(float[] values, double level, GridDefinition? grid = null)
    {
        var gr = grid ?? _grid;
        var g = Isobands.Extract(values, gr, level, double.PositiveInfinity);
        // finer grids need less smoothing and a smaller simplification tolerance
        bool fine = gr.CellSize < _grid.CellSize;
        return GeometrySmoothing.SmoothAndSimplify(g, fine ? 1 : SmoothingIterations, fine ? gr.CellSize * 0.1 : SimplifyTolerance);
    }

    // ---- thermal layers (1 km grid) -------------------------------------------------------------------

    public VectorLayer BuildThermal(LayerKind kind, Physics.ThermalFields f, string subtitle)
    {
        var layer = new VectorLayer { Title = kind.DisplayName, Subtitle = subtitle, Opacity = 0.75 };
        switch (kind.Type)
        {
            case LayerType.ThermalStrength:
                AddFilledContours(layer, f.WStar, ColorScale.ThermalStrength, f.Grid);
                AddLegend(layer, ColorScale.ThermalStrength);
                break;

            case LayerType.ThermalCeiling:
                AddFilledContours(layer, f.Ceiling, ColorScale.ThermalCeiling, f.Grid);
                // cumulus area as a translucent white overlay with outline; elsewhere thermals are blue (cloudless)
                var cu = new float[f.Cumulus.Length];
                for (int k = 0; k < cu.Length; k++) cu[k] = float.IsFinite(f.Ceiling[k]) ? f.Cumulus[k] : 0f;
                var cuGeom = Contour(cu, 0.5, f.Grid);
                if (!cuGeom.IsEmpty) layer.Polygons.Add(new StyledPolygon(cuGeom, ColorScale.CumulusFill, ColorScale.CumulusStroke, 1.5, Value: 1));
                AddLegend(layer, ColorScale.ThermalCeiling);
                layer.Legend.Add(new LegendItem(ColorScale.CumulusStroke, "bílý obrys = s kumuly (výška = základna)"));
                layer.Legend.Add(new LegendItem("#00FFFFFF", "bez obrysu = bezoblačná termika"));
                break;

            case LayerType.Overdevelopment:
                AddFilledContours(layer, f.Overdevelopment, ColorScale.Overdevelopment, f.Grid);
                AddLegend(layer, ColorScale.Overdevelopment);
                break;

            case LayerType.Spreading:
                AddFilledContours(layer, f.Spreading, ColorScale.Spreading, f.Grid);
                AddLegend(layer, ColorScale.Spreading);
                break;

            case LayerType.Lee:
                AddFilledContours(layer, f.Lee, ColorScale.Lee, f.Grid);
                AddLegend(layer, ColorScale.Lee);
                break;

            case LayerType.SolarRadiation:
                AddFilledContours(layer, f.Radiation, ColorScale.SolarRadiation, f.Grid);
                AddLegend(layer, ColorScale.SolarRadiation);
                break;

            case LayerType.Convergence:
                var conv = f.Convergence.Select(v => v * 1e4f).ToArray();
                AddFilledContours(layer, conv, ColorScale.Convergence, f.CoarseGrid);
                AddLegend(layer, ColorScale.Convergence);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
        return layer;
    }

    /// <summary>Symbol lattice spacing of the planning view (m).</summary>
    public double SymbolSpacing { get; init; } = 6000;

    /// <summary>
    /// Thermal quality score (m/s) of the planning view: W* reduced where the usable height above the terrain is low
    /// (&lt; 800 m), in the lee and where cumulus spread out and shade the ground. 0 where there are no usable thermals.
    /// Overdevelopment is not included – it is shown by symbols and an outline (validation: frequent false alarms).
    /// Validation (12 days, 1531 thermals): the low-ceiling penalty matches the data (fitted 0.59 m/s); spreading showed
    /// no measurable effect, so its penalty is small (0.3); lee is kept (too few thermals in the lee to judge).
    /// </summary>
    public static float[] FlightQuality(Physics.ThermalFields f, float[] elevation)
    {
        var q = new float[f.WStar.Length];
        for (int k = 0; k < q.Length; k++) q[k] = FlightQualityAt(f, k, elevation[k]);
        return q;
    }

    /// <inheritdoc cref="FlightQuality"/>
    public static float FlightQualityAt(Physics.ThermalFields f, int k, float elevation)
    {
        float w = f.WStar[k], ceil = f.Ceiling[k];
        if (!float.IsFinite(w) || !float.IsFinite(ceil) || !float.IsFinite(elevation)) return 0;
        float pen = 0.6f * Math.Clamp((800f - (ceil - elevation)) / 500f, 0f, 1f)
                  + 1.0f * Math.Clamp((f.Lee[k] - 0.25f) / 0.5f, 0f, 1f)
                  + 0.3f * Math.Clamp((f.Spreading[k] - 0.4f) / 0.4f, 0f, 1f);
        return Math.Max(0, w - pen);
    }

    /// <summary>
    /// Expected average climb of a glider (m/s) for a quality score – fitted on 12 validation days (hourly medians
    /// of IGC climbs vs forecast, May–Aug 2026; leave-one-day-out MAE 0.33 m/s). The vario climb is lower than W*
    /// (glider sink, thermal edges) and the spread between days is smaller than W* suggests.
    /// </summary>
    public static float ExpectedClimb(float quality) => quality > 0 ? 0.51f * quality + 0.56f : 0;

    /// <summary>
    /// Height (m AMSL) of the soaring wind of the planning view: 2/3 of the way from the terrain to the usable thermal
    /// height (the dry top, or 700 m above the terrain where there are no thermals).
    /// </summary>
    public static float PlanWindHeight(Physics.ThermalFields f, int k, float elevation)
    {
        float top = float.IsFinite(f.Ceiling[k]) ? f.Ceiling[k] : float.IsFinite(f.Top[k]) ? f.Top[k] : elevation + 700;
        return elevation + 2f / 3f * Math.Max(0, top - elevation);
    }

    /// <summary>
    /// Wind (map oriented, m/s) in the 5 km cell <paramref name="k"/> at a height AMSL: linear between the 10 m wind and
    /// the wind heights, held constant below the lowest and above the highest. Null without wind data.
    /// </summary>
    public static (float U, float V)? WindAt(ForecastHour hour, IReadOnlyList<int> heights, int k, float z)
    {
        var levels = new List<(float Z, float U, float V)>();
        if (hour.Get(FieldNames.WindU10) is { } u10 && hour.Get(FieldNames.WindV10) is { } v10 && float.IsFinite(u10[k]))
        {
            float ground = hour.Get(FieldNames.ModelTerrain) is { } hs && float.IsFinite(hs[k]) ? hs[k] : float.NegativeInfinity;
            if (float.IsFinite(ground)) levels.Add((ground + 10, u10[k], v10[k]));
        }
        foreach (var h in heights.Order())
            if (hour.Get(FieldNames.WindU(h)) is { } u && hour.Get(FieldNames.WindV(h)) is { } v && float.IsFinite(u[k]) && float.IsFinite(v[k])
                && (levels.Count == 0 || h > levels[^1].Z))
                levels.Add((h, u[k], v[k]));
        if (levels.Count == 0) return null;
        if (z <= levels[0].Z) return (levels[0].U, levels[0].V);
        for (int q = 1; q < levels.Count; q++)
            if (z <= levels[q].Z)
            {
                var (z0, ua, va) = levels[q - 1];
                var (z1, ub, vb) = levels[q];
                float t = (z - z0) / (z1 - z0);
                return (ua + (ub - ua) * t, va + (vb - va) * t);
            }
        return (levels[^1].U, levels[^1].V);
    }

    /// <summary>
    /// Combined planning view: thermal quality, cloud symbols, overdevelopment and convergence outlines; with
    /// <paramref name="hour"/> also wind arrows at 2/3 of the thermal height (<see cref="PlanWindHeight"/>).
    /// </summary>
    public VectorLayer BuildFlightPlan(Physics.ThermalFields f, float[] elevation, string subtitle,
        ForecastHour? hour = null, IReadOnlyList<int>? windHeights = null)
    {
        var g = f.Grid;
        int step = Math.Max(1, (int)Math.Round(SymbolSpacing / g.CellSize));
        var layer = new VectorLayer
        {
            Title = new LayerKind(LayerType.FlightPlan).DisplayName, Subtitle = subtitle, Opacity = 0.7,
            SymbolSpacing = step * g.CellSize,
        };

        AddFilledContours(layer, FlightQuality(f, elevation), ColorScale.FlightQuality, g);

        // lee: diagonal hatching (sink, broken thermals) – denser for strong lee
        foreach (var (level, spacing) in new[] { (0.35, 10.0), (0.65, 5.0) })
        {
            var leeGeom = Contour(f.Lee, level, g);
            if (!leeGeom.IsEmpty) layer.Polygons.Add(new StyledPolygon(leeGeom, null, Value: level, Hatch: ColorScale.LeeHatch, HatchSpacing: spacing, HatchBackslash: true));
        }

        // convergence: the opposite of lee (rising air) – hatching in the other direction, denser for strong convergence
        var conv = f.Convergence.Select(v => v * 1e4f).ToArray();
        foreach (var (level, spacing) in new[] { (1.0, 10.0), (2.0, 5.0) })
        {
            var convGeom = Contour(conv, level, f.CoarseGrid);
            if (!convGeom.IsEmpty)
                layer.Polygons.Add(new StyledPolygon(convGeom, null, Value: level, Hatch: ColorScale.ConvergenceStroke, HatchSpacing: spacing));
        }
        var odGeom = Contour(f.Overdevelopment, 0.6, g);
        if (!odGeom.IsEmpty) layer.Polygons.Add(new StyledPolygon(odGeom, null, ColorScale.OverdevelopmentStroke, 2.2, Dashed: true, Value: 0.6));

        // cloud symbols: one per step × step window (window means), the most significant phenomenon wins
        var cells = new Dictionary<(int I, int J), (SymbolKind? Kind, int Amount)>();
        for (int J = 0; J * step < g.Ny; J++)
            for (int I = 0; I * step < g.Nx; I++)
            {
                double sumOd = 0, sumSp = 0, sumCu = 0, sumCc = 0, sumSt = 0; int n = 0, usable = 0, flyable = 0;
                for (int j = J * step; j < Math.Min(g.Ny, (J + 1) * step); j++)
                    for (int i = I * step; i < Math.Min(g.Nx, (I + 1) * step); i++)
                    {
                        int k = j * g.Nx + i;
                        if (!float.IsFinite(elevation[k]) || !float.IsFinite(f.WStar[k])) continue;
                        n++;
                        sumOd += f.Overdevelopment[k];
                        sumSp += f.Spreading[k];
                        sumCu += f.Cumulus[k];
                        if (f.CumulusCover.Length > k) sumCc += f.CumulusCover[k];
                        if (f.Storm.Length > k) sumSt += f.Storm[k];
                        if (float.IsFinite(f.Ceiling[k])) usable++;
                        if (FlightQualityAt(f, k, elevation[k]) >= 1.0f) flyable++;  // same threshold as "weak thermals" in the fill
                    }
                if (n < step * step / 2) continue; // mostly outside the data area
                double storm = sumSt / n;
                SymbolKind? kind = storm >= 0.35 ? SymbolKind.Cumulonimbus
                    : sumOd / n >= 0.6 ? SymbolKind.Congestus
                    : sumSp / n >= 0.5 ? SymbolKind.Stratocumulus
                    : sumCu / n >= 0.5 && usable >= n * 0.3 ? SymbolKind.Cumulus
                    : flyable >= n * 0.3 ? SymbolKind.Blue
                    : null;
                // cumulus amount from the covered sky share: < 20 % few, < 40 % scattered, more = many (beyond ~55 % → Sc)
                double cover = sumCc / n;
                // amount is meaningful only for Cu (cover) and Cb (showers / thunder); 1 otherwise so it does not count as a change
                int amount = kind switch
                {
                    SymbolKind.Cumulonimbus => storm >= 0.85 ? 2 : 1,
                    SymbolKind.Cumulus => f.CumulusCover.Length == 0 ? 2 : cover < 0.2 ? 1 : cover < 0.4 ? 2 : 3,
                    _ => 1,
                };
                cells[(I, J)] = (kind, amount);
            }

        // majority filter over 3 × 3 windows: removes the salt-and-pepper changes of the cloud type between neighbouring
        // windows (noise of the forecast, not a real boundary); storms are always kept – they matter most
        foreach (var ((I, J), (kind, amount)) in cells)
        {
            SymbolKind? k2 = kind;
            int a2 = amount;
            if (kind != SymbolKind.Cumulonimbus)
            {
                var around = new List<(SymbolKind? Kind, int Amount)>(9);
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                        if (cells.TryGetValue((I + di, J + dj), out var c)) around.Add(c);
                var major = around.GroupBy(c => c.Kind).OrderByDescending(gr => gr.Count()).First();
                if (major.Key != kind && major.Count() * 2 > around.Count && major.Key != SymbolKind.Cumulonimbus) k2 = major.Key;
                if (k2 == SymbolKind.Cumulus)
                {
                    var amounts = around.Where(c => c.Kind == SymbolKind.Cumulus).Select(c => c.Amount).OrderBy(x => x).ToList();
                    a2 = amounts.Count > 0 ? amounts[amounts.Count / 2] : 2;
                }
                else if (k2 != kind) a2 = 1;
            }
            if (k2 is { } sk)
                layer.Symbols.Add(new MapSymbol(g.X0 + (I + 0.5) * step * g.CellSize, g.Y0 + (J + 0.5) * step * g.CellSize, sk, I, J, a2));
        }

        // soaring wind: arrows on the corners of every eighth symbol window (between the cloud symbols, ~48 km apart – the
        // user found denser ones covering the map); the wind of the 5 km cell at 2/3 of the thermal height of the 1 km cell
        // under the arrow
        if (hour != null && windHeights != null)
        {
            const int every = 8;
            for (int j = every * step; j < g.Ny; j += every * step)
                for (int i = every * step; i < g.Nx; i += every * step)
                {
                    int k = j * g.Nx + i;
                    if (!float.IsFinite(elevation[k]) || !float.IsFinite(f.WStar[k])) continue;
                    double x = g.X0 + i * g.CellSize, y = g.Y0 + j * g.CellSize;
                    int ci = (int)Math.Floor((x - _grid.X0) / _grid.CellSize), cj = (int)Math.Floor((y - _grid.Y0) / _grid.CellSize);
                    if (ci < 0 || cj < 0 || ci >= _grid.Nx || cj >= _grid.Ny) continue;
                    if (WindAt(hour, windHeights, cj * _grid.Nx + ci, PlanWindHeight(f, k, elevation[k])) is { } w)
                        layer.Arrows.Add(new WindArrow(x, y, w.U, w.V));
                }
        }

        AddLegend(layer, ColorScale.FlightQuality);
        if (layer.Arrows.Count > 0) layer.Legend.Add(new LegendItem("#202020", "šipky – vítr ve 2/3 výšky termiky (kam fouká)"));
        layer.Legend.Add(new LegendItem(ColorScale.BlueThermalSymbol, "modrý kroužek – bezoblačná termika (bez kumulů)"));
        layer.Legend.Add(new LegendItem(ColorScale.CumulusSymbolFill, "Cu – kumuly: 1 obláček málo, 2 rozptýleně, 3 hodně"));
        layer.Legend.Add(new LegendItem(ColorScale.StratocumulusSymbolFill, "Sc – rozlévání, stínění"));
        layer.Legend.Add(new LegendItem(ColorScale.CumulusSymbolFill, "věžovitý Cu – přerůstá (riziko přeháněk)"));
        layer.Legend.Add(new LegendItem(ColorScale.CumulonimbusSymbolFill, "Cb – přeháňky (déšť), s bleskem bouřky"));
        layer.Legend.Add(new LegendItem(ColorScale.LeeHatch, "šrafování /// : závětří – klesání (hustší = silné)"));
        layer.Legend.Add(new LegendItem(ColorScale.OverdevelopmentStroke, "čárkovaně: riziko přerůstání ≥ 60 %"));
        layer.Legend.Add(new LegendItem(ColorScale.ConvergenceStroke, "šrafování \\\\\\ : konvergence – stoupavý pás (hustší = silná)"));
        return layer;
    }

    public VectorLayer BuildSolarDaily(float[] kwh, GridDefinition fineGrid, string subtitle)
    {
        var layer = new VectorLayer { Title = new LayerKind(LayerType.SolarDaily).DisplayName, Subtitle = subtitle, Opacity = 0.75 };
        if (kwh.Length == fineGrid.Nx * fineGrid.Ny) AddFilledContours(layer, kwh, ColorScale.SolarDaily, fineGrid);
        AddLegend(layer, ColorScale.SolarDaily);
        return layer;
    }

    public VectorLayer BuildThermalEnd(float[] endHour, GridDefinition fineGrid, string subtitle)
    {
        var layer = new VectorLayer { Title = new LayerKind(LayerType.ThermalEnd).DisplayName, Subtitle = subtitle, Opacity = 0.75 };
        if (endHour.Length == fineGrid.Nx * fineGrid.Ny) AddFilledContours(layer, endHour, ColorScale.ThermalEnd, fineGrid);
        AddLegend(layer, ColorScale.ThermalEnd);
        return layer;
    }

    // ---- ridge forecast ----------------------------------------------------------------------------------

    /// <summary>Distance (m) the slope view reaches beyond the ends of the ridge axis and to each side of it.</summary>
    public const double SlopeViewBeyond = 3000, SlopeViewSide = 7000;

    /// <summary>
    /// The parts of the slope view that do not depend on the hour – the view band, terrain contours, crest line and
    /// the terrain above each slice height. Built once per terrain: the contours alone took most of every slope layer.
    /// </summary>
    private sealed class SlopeStatic
    {
        public required Physics.SlopeModel Model { get; init; }
        public required Polygon Area { get; init; }
        public required (double W, double S, double E, double N) Bounds { get; init; }
        public required IReadOnlyList<StyledLine> Relief { get; init; }
        public System.Collections.Concurrent.ConcurrentDictionary<int, Lazy<Geometry>> Ground { get; } = new();
    }

    private volatile SlopeStatic? _slopeStatic;
    private readonly object _slopeStaticLock = new();

    private SlopeStatic GetSlopeStatic(Physics.SlopeModel model)
    {
        if (_slopeStatic is { } st && st.Model == model) return st;
        lock (_slopeStaticLock)
        {
            if (_slopeStatic is { } again && again.Model == model) return again;
            var terrain = model.Terrain;
            var g = terrain.Grid;
            var gf = new GeometryFactory();

            // the view: a band along the ridge axis (not the whole computation window)
            (double X, double Y) P(double along, double across) =>
                (terrain.AxisStart.X + terrain.Along.X * along + terrain.Across.X * across,
                 terrain.AxisStart.Y + terrain.Along.Y * along + terrain.Across.Y * across);
            var corners = new[] { P(-SlopeViewBeyond, -SlopeViewSide), P(terrain.AxisLength + SlopeViewBeyond, -SlopeViewSide),
                                  P(terrain.AxisLength + SlopeViewBeyond, SlopeViewSide), P(-SlopeViewBeyond, SlopeViewSide) };
            var area = gf.CreatePolygon(corners.Append(corners[0]).Select(c => new Coordinate(c.X, c.Y)).ToArray());
            var env = area.EnvelopeInternal;
            var (w, s) = UtmProjection.Zone33.Inverse(env.MinX, env.MinY);
            var (e, n) = UtmProjection.Zone33.Inverse(env.MaxX, env.MaxY);

            // contour lines of the terrain every 50 m (thicker every 100 m), the crest line and the view outline
            var relief = new List<StyledLine>();
            for (int level = 250; level <= 850; level += 50)
            {
                var lines = SlopeClip(Contour(terrain.Elevation, level, g).Boundary, area);
                if (!lines.IsEmpty) relief.Add(new StyledLine(lines, ColorScale.SlopeContour, level % 100 == 0 ? 0.9 : 0.4));
            }
            var crest = model.CrestOffsets;
            var pts = Enumerable.Range(0, crest.Length).Select(i => terrain.SectionPoint(i, crest[i])).Select(c => new Coordinate(c.X, c.Y)).ToArray();
            if (pts.Length >= 2) relief.Add(new StyledLine(gf.CreateLineString(pts), ColorScale.SlopeCrest, 2.5));
            relief.Add(new StyledLine(area.Boundary, ColorScale.SlopeArea, 1.5, Dashed: true));

            return _slopeStatic = new SlopeStatic { Model = model, Area = area, Bounds = (w, s, e, n), Relief = relief };
        }
    }

    /// <summary>
    /// Clips to the slope view. Contour polygons from the fine terrain grid can be slightly self-intersecting: the
    /// classic overlay then throws "non-noded intersection", so clip with the robust OverlayNG and repair the geometry
    /// if even that fails.
    /// </summary>
    private static Geometry SlopeClip(Geometry geo, Geometry area)
    {
        if (geo.IsEmpty) return geo;
        try { return OverlayNGRobust.Overlay(geo, area, SpatialFunction.Intersection); }
        catch (TopologyException)
        {
            return OverlayNGRobust.Overlay(GeometryFixer.Fix(geo), area, SpatialFunction.Intersection);
        }
    }

    /// <summary>A slice of the ridge forecast: lift, terrain above the slice, wind, showers, thermal breakup, ideal track.</summary>
    public VectorLayer BuildSlope(Physics.SlopeModel.SlopeHour? hour, Physics.SlopeSlice? slice, Physics.SlopeModel model, int height, string subtitle)
    {
        var terrain = model.Terrain;
        var g = terrain.Grid;
        var gf = new GeometryFactory();
        var st = GetSlopeStatic(model);
        var area = st.Area;
        var layer = new VectorLayer
        {
            Title = $"{SlopeSite.Name} · {height} m n. m.", Subtitle = subtitle, Opacity = 0.8, Bounds = st.Bounds,
        };
        Geometry Clip(Geometry geo) => SlopeClip(geo, area);
        void AddRelief() => layer.Lines.AddRange(st.Relief);

        if (hour is null || slice is null)
        {
            AddRelief();
            layer.Legend.Add(new LegendItem(ColorScale.SlopeCrest, "hrana svahu"));
            layer.Legend.Add(new LegendItem("#FFFFFF", "svah jen pro předpověď z ICON-D2 (první 2 dny)"));
            return layer;
        }

        for (int l = 0; l < ColorScale.SlopeLift.Levels.Length; l++)
        {
            var band = Clip(Contour(slice.Lift, ColorScale.SlopeLift.Levels[l], g));
            if (!band.IsEmpty) layer.Polygons.Add(new StyledPolygon(band, ColorScale.SlopeLift.Colors[l], Value: ColorScale.SlopeLift.Levels[l]));
        }
        var ground = st.Ground.GetOrAdd(height, h => new Lazy<Geometry>(() => Clip(Contour(terrain.Elevation, h, g)))).Value;
        if (!ground.IsEmpty) layer.Polygons.Add(new StyledPolygon(ground, ColorScale.SlopeTerrain, ColorScale.SlopeCrest, 1, Value: height));

        var broken = Clip(Contour(slice.Disruption, 0.5, g));
        if (!broken.IsEmpty)
            layer.Polygons.Add(new StyledPolygon(broken, null, Value: 0.5, Hatch: ColorScale.SlopeDisruptionHatch, HatchSpacing: 7, HatchBackslash: true));
        if (hour.Shower is { } shower)
        {
            var rain = Clip(Contour(shower, 0.1, g));
            if (!rain.IsEmpty) layer.Polygons.Add(new StyledPolygon(rain, null, Value: 0.1, Hatch: ColorScale.SlopeShowerHatch, HatchSpacing: 6));
        }
        if (hour.Thunder is { } thunder)
        {
            var storm = Clip(Contour(thunder, 0.5, g));
            if (!storm.IsEmpty) layer.Polygons.Add(new StyledPolygon(storm, null, ColorScale.ThunderStroke, 2.5, Dashed: true, Value: 1));
        }
        AddRelief();

        // wind in the slice every 1.6 km inside the view
        int step = Math.Max(1, (int)Math.Round(1600 / g.CellSize));
        for (int j = step / 2; j < g.Ny; j += step)
            for (int i = step / 2; i < g.Nx; i += step)
            {
                int k = j * g.Nx + i;
                double x = g.CenterX(i), y = g.CenterY(j);
                var (along, across) = terrain.ToAxis(x, y);
                along *= SlopeTerrain.SectionSpacing;
                if (along < -SlopeViewBeyond || along > terrain.AxisLength + SlopeViewBeyond || Math.Abs(across) > SlopeViewSide) continue;
                if (float.IsFinite(slice.U[k]) && float.IsFinite(slice.V[k]))
                    layer.Arrows.Add(new WindArrow(x, y, slice.U[k], slice.V[k]));
            }

        // ideal track: continuous pieces of the same lift class
        int Class(float lift) => Array.FindLastIndex(ColorScale.SlopeTrack, c => lift >= c.Min);
        var run = new List<Coordinate>();
        int runClass = -1;
        void Flush()
        {
            if (run.Count >= 2 && runClass >= 0)
            {
                var (_, color, width) = ColorScale.SlopeTrack[runClass];
                layer.Lines.Add(new StyledLine(gf.CreateLineString(run.ToArray()), color, width));
            }
            run.Clear();
        }
        foreach (var p in slice.Track)
        {
            if (p is null) { Flush(); runClass = -1; continue; }
            int c = Class(p.Lift);
            var pt = new Coordinate(p.X, p.Y);
            if (c != runClass && run.Count > 0)
            {
                var last = run[^1];
                Flush();
                run.Add(last); // pieces touch
            }
            runClass = c;
            run.Add(pt);
        }
        Flush();

        AddLegend(layer, ColorScale.SlopeLift);
        layer.Legend.Add(new LegendItem(ColorScale.SlopeTerrain, $"terén nad {height} m"));
        layer.Legend.Add(new LegendItem(ColorScale.SlopeCrest, "hrana svahu (stoupá od západu); tenké čáry: vrstevnice po 50 m"));
        foreach (var (min, color, _) in ColorScale.SlopeTrack)
            layer.Legend.Add(new LegendItem(color, $"ideální stopa – stoupání ≥ {min:0.#} m/s"));
        layer.Legend.Add(new LegendItem(ColorScale.SlopeDisruptionHatch, "šrafy \\\\\\ : termika rozbíjí svahové proudění"));
        layer.Legend.Add(new LegendItem(ColorScale.SlopeShowerHatch, "šrafy /// : přeháňky"));
        layer.Legend.Add(new LegendItem(ColorScale.ThunderStroke, "čárkovaně: bouřky"));
        return layer;
    }

    private static void AddLegend(VectorLayer layer, ColorScale scale)
    {
        for (int l = 0; l < scale.Levels.Length; l++) layer.Legend.Add(new LegendItem(scale.Colors[l], scale.Labels[l]));
    }
}
