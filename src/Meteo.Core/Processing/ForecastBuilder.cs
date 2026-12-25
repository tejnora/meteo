using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Meteo.Core.Dwd;
using Meteo.Core.Geo;
using Meteo.Core.Model;
using Meteo.Core.Storage;

namespace Meteo.Core.Processing;

/// <summary>
/// Builds a <see cref="ForecastRun"/> from DWD ICON open data:
/// days 1–2 from ICON-D2 (2.2 km, up to +48 h), later hours from ICON-EU (6.5 km, hourly up to +78 h).
/// Only daytime hours are processed. All fields are resampled onto the 5 km UTM grid.
/// </summary>
public sealed class ForecastBuilder
{
    private readonly ForecastOptions _opt;
    private readonly DwdOpenDataClient _client;
    private readonly IForecastStore _store;
    private readonly Resampler _resampler;
    private readonly Func<DateTime> _utcNow;
    private readonly ConcurrentDictionary<(string Model, DateTime Run, string Var, int Lead), (float[] Coarse, float[]? Detail)> _accumulated = new();
    private readonly Lock _windowLock = new();
    private LatLonWindow? _detailWindow;
    private LatLonWindow? _slopeWindow;
    private readonly IconGrids _grids;
    private readonly ConcurrentDictionary<(string Model, DateTime Run), Task<LatLonGrid>> _soilType = new();
    private PrecipHistory? _history;
    /// <summary>5 km cells with a meteogram profile (sorted, distinct; empty = none).</summary>
    private int[] _profileCells = [];

    /// <summary>Static (time-invariant) fields are reused for this long, then downloaded again.</summary>
    private static readonly TimeSpan StaticMaxAge = TimeSpan.FromDays(30);
    private static readonly DateTime Epoch = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public ForecastBuilder(ForecastOptions options, DwdOpenDataClient client, IForecastStore store, Func<DateTime>? utcNow = null)
    {
        _opt = options;
        _client = client;
        _store = store;
        _resampler = new Resampler(options.Grid);
        _grids = new IconGrids(client, options.Grid);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    // ---------------------------------------------------------------------------------------------

    public async Task<ForecastRun> BuildAsync(IProgress<ForecastProgress>? progress, CancellationToken ct)
    {
        var now = _utcNow();
        var wanted = WantedValidTimes(now);
        _profileCells = ProfileCells();
        Report(progress, "Hledám poslední běhy modelů…", 0, 1);

        var d2 = _opt.IconD2;
        var eu = _opt.IconEu;
        var runD2 = d2 is null ? null : _opt.IconD2Run ?? await FindLatestRunAsync(d2, now, ct);
        var runEu = _opt.IconEuRun ?? await FindLatestRunAsync(eu, now, ct);
        int LeadOf(DateTime valid, DateTime? r) => r is { } x ? (int)Math.Round((valid - x).TotalHours) : -1;

        var plan = new List<(DateTime Valid, IconModel Model, DateTime Run, int Lead)>();
        foreach (var valid in wanted)
        {
            int l2 = LeadOf(valid, runD2), le = LeadOf(valid, runEu);
            if (d2 is not null && d2.HasLead(l2)) plan.Add((valid, d2, runD2!.Value, l2));
            else if (eu.HasLead(le)) plan.Add((valid, eu, runEu!.Value, le));
        }
        if (plan.Count == 0) throw new InvalidOperationException("Na DWD nejsou k dispozici žádná data pro požadované hodiny.");

        // Vertical structure per model (HHL) and the model levels needed for the wind heights.
        // ICON-D2 does not cover the eastern edge of the grid (incl. part of Moravia, ~18.4° E+):
        // those cells are filled from ICON-EU for the same valid time.
        VerticalInfo? vD2 = null, vEu = null;
        bool[]? gap = null;
        if (plan.Any(p => p.Model == d2))
        {
            Report(progress, "ICON-D2: výšky modelových hladin (HHL)…", 0, 1);
            vD2 = await GetVerticalAsync(d2!, runD2!.Value, null, ct);
            var ground = vD2.Hhl[vD2.SurfaceHalfLevel];
            gap = ground.Select(float.IsNaN).ToArray();
            if (!gap.Any(g => g) || runEu is null) gap = null;
        }
        if (plan.Any(p => p.Model == eu) || gap != null)
        {
            Report(progress, "ICON-EU: výšky modelových hladin (HHL)…", 0, 1);
            var mask = plan.Any(p => p.Model == eu) ? null : gap;
            vEu = await GetVerticalAsync(eu, runEu!.Value, mask, ct);
        }
        // the ICON-EU hours filling the eastern edge need profiles only when a meteogram point lies there
        bool gapProfiles = gap != null && _profileCells.Any(c => gap[c]);

        // rain of the past hours (for the 24 / 48 h sums) up to the start of the newest run; the rest comes from the runs
        _history = new PrecipHistory(_store, _client, _resampler, _grids);
        var historyModels = new[] { runD2 is null ? null : d2, eu }.OfType<IconModel>().ToList();
        var historyEnd = runD2 ?? runEu!.Value;
        var historyStart = plan[0].Valid.AddHours(-48);
        await _history.UpdateAsync(historyModels, historyStart, historyEnd, msg => Report(progress, msg, 0, 1), ct);

        Report(progress, $"Hladiny pro vítr: ICON-D2 {vD2?.NeededLevels.Count ?? 0}, ICON-EU {vEu?.NeededLevels.Count ?? 0}", 0, 1);
        // 12 instantaneous single-level fields + 4 time-averaged/accumulated ones + soil water layers + u,v per level
        int FilesPerHour(VerticalInfo v, bool profiles = true) =>
            17 + Physics.SoilMoisture.LayerTopsCm.Length + 2 * v.NeededLevels.Count + v.SlopeFiles + (profiles ? v.ProfileFiles : 0);
        int total = plan.Sum(p => p.Model == d2 ? FilesPerHour(vD2!) + (gap != null ? FilesPerHour(vEu!, gapProfiles) : 0) : FilesPerHour(vEu!));
        // the first hour of each continuous block also needs the previous step of the 4 averaged fields
        int blocks = plan.Where((p, k) => k == 0 || plan[k - 1].Model != p.Model || plan[k - 1].Lead != p.Model.PreviousLead(p.Lead)).Count();
        total += 4 * blocks * (gap != null ? 2 : 1);
        int done = 0;
        _accumulated.Clear();
        var run = new ForecastRun { Grid = _opt.Grid, CreatedUtc = now, WindHeights = _opt.WindHeights.ToList() };

        foreach (var p in plan)
        {
            ct.ThrowIfCancellationRequested();
            var local = TimeZoneInfo.ConvertTimeFromUtc(p.Valid, _opt.TimeZone);
            void Tick() => Report(progress, $"{p.Model.Name} {p.Run:dd.MM. HH}Z +{p.Lead} h → {local:ddd dd.MM. HH:mm}", Interlocked.Increment(ref done), total);
            var hour = await BuildHourAsync(p.Model, p.Run, p.Lead, p.Valid, p.Model == d2 ? vD2! : vEu!, true, Tick, ct);

            if (p.Model == d2 && gap != null)
            {
                int le = LeadOf(p.Valid, runEu);
                if (eu.HasLead(le))
                {
                    void TickEu() => Report(progress, $"ICON-EU doplnění okraje → {local:ddd dd.MM. HH:mm}", Interlocked.Increment(ref done), total);
                    var euHour = await BuildHourAsync(eu, runEu!.Value, le, p.Valid, vEu!, gapProfiles, TickEu, ct);
                    FillGaps(hour, euHour, gap);
                    MeteogramProfile.FillGaps(hour, euHour, gap);
                }
            }
            run.Hours.Add(hour);
        }

        if (_detailWindow != null && run.Hours.Any(h => h.Fields.ContainsKey(FieldNames.Detail(FieldNames.SensibleHeat))))
            run = new ForecastRun { Grid = run.Grid, CreatedUtc = run.CreatedUtc, WindHeights = run.WindHeights, DetailWindow = _detailWindow, Hours = run.Hours };
        _store.Save(run);
        Report(progress, $"Hotovo: {run.Hours.Count} hodin, staženo {_client.BytesDownloaded / 1_048_576} MB", total, total);
        return run;

        void Report(IProgress<ForecastProgress>? pr, string msg, int d, int t) =>
            pr?.Report(new ForecastProgress(msg, d, t, _client.BytesDownloaded));
    }

    /// <summary>Distinct 5 km cells of <see cref="ForecastOptions.ProfilePoints"/> inside the grid.</summary>
    private int[] ProfileCells()
    {
        var g = _opt.Grid;
        var cells = new SortedSet<int>();
        foreach (var (lat, lon) in _opt.ProfilePoints?.Invoke() ?? [])
        {
            var (x, y) = UtmProjection.Zone33.Forward(lon, lat);
            int i = (int)Math.Floor((x - g.X0) / g.CellSize), j = (int)Math.Floor((y - g.Y0) / g.CellSize);
            if (i >= 0 && j >= 0 && i < g.Nx && j < g.Ny) cells.Add(j * g.Nx + i);
        }
        return cells.ToArray();
    }

    /// <summary>The lead itself if the model publishes it, otherwise the previous published one (3-hourly ICON-EU beyond +78 h).</summary>
    private static int PublishedLead(IconModel m, int lead)
    {
        while (lead > 0 && !m.HasLead(lead)) lead--;
        return lead;
    }

    private static float[] KelvinToCelsius(float[] v)
    {
        for (int i = 0; i < v.Length; i++) v[i] -= 273.15f;
        return v;
    }

    /// <summary>Copies values from <paramref name="source"/> into cells of <paramref name="target"/> that lie outside its model domain.</summary>
    private static void FillGaps(ForecastHour target, ForecastHour source, bool[] gap)
    {
        foreach (var (name, dst) in target.Fields)
        {
            if (!source.Fields.TryGetValue(name, out var src) || dst.Length != gap.Length || src.Length != gap.Length) continue;
            for (int k = 0; k < dst.Length; k++)
                if (gap[k]) dst[k] = src[k];
        }
    }

    /// <summary>
    /// Valid times (UTC) of the daytime hours of the next <see cref="ForecastOptions.Days"/> local days, not in the past.
    /// A day whose daytime hours are already over does not count (in the evening the days start tomorrow).
    /// </summary>
    public IReadOnlyList<DateTime> WantedValidTimes(DateTime nowUtc)
    {
        var res = new List<DateTime>();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, _opt.TimeZone));
        int days = 0;
        for (int d = 0; days < _opt.Days && d <= _opt.Days; d++)
        {
            var date = today.AddDays(d);
            int before = res.Count;
            for (int h = _opt.DayStartHour; h <= _opt.DayEndHour; h++)
            {
                var local = date.ToDateTime(new TimeOnly(h, 0), DateTimeKind.Unspecified);
                if (_opt.TimeZone.IsInvalidTime(local)) continue;
                var utc = TimeZoneInfo.ConvertTimeToUtc(local, _opt.TimeZone);
                if (utc >= nowUtc.AddHours(-1)) res.Add(utc);
            }
            if (res.Count > before) days++;
        }
        return res;
    }

    /// <summary>Most recent run whose last needed file is already published.</summary>
    private async Task<DateTime?> FindLatestRunAsync(IconModel model, DateTime nowUtc, CancellationToken ct)
    {
        var t = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, nowUtc.Hour / model.RunInterval * model.RunInterval, 0, 0, DateTimeKind.Utc);
        for (int k = 0; k < 8; k++, t = t.AddHours(-model.RunInterval))
        {
            // The open-data server keeps roughly the last 24 h of runs.
            if (nowUtc - t > TimeSpan.FromHours(23)) break;
            var probe = model.SingleLevelUrl(t, model.MaxLead, "ww");
            if (await _client.ExistsAsync(probe, ct)) return t;
        }
        return null;
    }

    // ---- vertical structure ------------------------------------------------------------------------

    private sealed class VerticalInfo
    {
        public required int SurfaceHalfLevel { get; init; }      // index of the lowest half level (= ground)
        public required Dictionary<int, float[]> Hhl { get; init; } // half level -> height AMSL on our grid
        public required List<int> NeededLevels { get; init; }    // full model levels to download
        public float[]? DetailGround { get; init; }              // model terrain in full resolution (ICON-D2, detail window)
        public Dictionary<int, float[]>? SlopeHhl { get; init; } // half level -> height AMSL in full resolution on the slope window
        public List<int> SlopeLevels { get; init; } = new();     // full levels kept on the slope window, from the ground upwards
        public HashSet<int> SlopeTLevels { get; init; } = new(); // of these, the levels with temperature
        public List<int> ProfileLow { get; init; } = new();      // meteogram: levels with t, qv, clc, u, v (ground upwards)
        public List<int> ProfileHigh { get; init; } = new();     // meteogram: levels above them with clc only
        /// <summary>Model-level (and surface pressure) files downloaded per hour only for the meteogram profiles.</summary>
        public int ProfileFiles => ProfileLow.Count + ProfileHigh.Count == 0 ? 0
            : 3 * ProfileLow.Count + ProfileHigh.Count + 2 * ProfileLow.Count(l => !NeededLevels.Contains(l)) + 1;
        /// <summary>Model-level files downloaded per hour only for the slope window.</summary>
        public int SlopeFiles => 2 * SlopeLevels.Count(l => !NeededLevels.Contains(l)) + SlopeTLevels.Count;
        public float[] SlopeFullHeight(int level)
        {
            var a = SlopeHhl![level]; var b = SlopeHhl[level + 1];
            var r = new float[a.Length];
            for (int i = 0; i < r.Length; i++) r[i] = 0.5f * (a[i] + b[i]);
            return r;
        }
        public float[] FullHeight(int level) // full level k lies between half levels k and k+1
        {
            var a = Hhl[level]; var b = Hhl[level + 1];
            var r = new float[a.Length];
            for (int i = 0; i < r.Length; i++) r[i] = 0.5f * (a[i] + b[i]);
            return r;
        }
    }

    /// <param name="mask">Cells for which wind levels are needed (null = all cells).</param>
    private async Task<VerticalInfo> GetVerticalAsync(IconModel model, DateTime runUtc, bool[]? mask, CancellationToken ct)
    {
        int maxH = _opt.WindHeights.Count > 0 ? _opt.WindHeights.Max() : 0;
        // the meteogram profiles reach higher than the wind layers
        if (_profileCells.Length > 0) maxH = Math.Max(maxH, _opt.ProfileTop);
        string key = $"{model.Directory}_hhl_{_opt.Grid.CellSize:0}m_{maxH}{(model.Native ? "_native" : "")}";
        bool wantDetail = _opt.KeepDetail && model.Directory == "icon-d2";
        bool wantSlope = _opt.SlopeForecast && model.Directory == "icon-d2";
        var cached = _store.LoadStatic(key);
        // the time of saving is stored with the fields ("meta" = [surface level, days since 2000-01-01]), so it works for
        // any store - a file date exists only in the file store
        bool fresh = cached != null && cached.TryGetValue("meta", out var meta) && meta.Length >= 2
                     && _utcNow() - Epoch.AddDays(meta[1]) < StaticMaxAge
                     && (!wantDetail || cached.ContainsKey("hrground"))
                     && (!wantSlope || cached.ContainsKey("slwin"));
        Dictionary<int, float[]> hhl;
        int surface;
        float[]? detailGround = null;
        Dictionary<int, float[]>? slopeHhl = wantSlope ? new() : null;
        if (fresh)
        {
            surface = (int)cached!["meta"][0];
            hhl = cached.Where(kv => kv.Key.StartsWith("hhl")).ToDictionary(kv => int.Parse(kv.Key[3..]), kv => kv.Value);
            detailGround = cached.GetValueOrDefault("hrground");
            if (wantSlope)
            {
                slopeHhl = cached.Where(kv => kv.Key.StartsWith("slz")).ToDictionary(kv => int.Parse(kv.Key[3..]), kv => kv.Value);
                var p = cached["slwin"];
                double D(int q) => (double)p[2 * q] + p[2 * q + 1];
                lock (_windowLock) _slopeWindow ??= new LatLonWindow(D(0), D(1), D(2), D(3), (int)Math.Round(D(4)), (int)Math.Round(D(5)));
            }
        }
        else
        {
            surface = 0;
            if (model.ArchiveRoot is null) // the archive (object storage) has no directory index
            {
                var names = await _client.ListAsync(model.HhlListingUrl(runUtc), ct);
                surface = names.Select(model.HhlLevelOf).OfType<int>().DefaultIfEmpty(0).Max();
            }
            if (surface == 0) surface = model.SurfaceHalfLevel;

            hhl = new Dictionary<int, float[]>();
            // Download from the ground upwards until the full level is above maxH everywhere.
            for (int k = surface; k >= 1; k--)
            {
                var src = await _grids.GetAsync(model, runUtc, model.TimeInvariantUrl(runUtc, k, "hhl"), ct);
                hhl[k] = _resampler.Resample(src);
                if (k == surface && wantDetail && WindowFor(src) is { } win) detailGround = win.Cut(src);
                if (slopeHhl != null && SlopeWindowFor(src) is { } sw) slopeHhl[k] = sw.Cut(src);
                if (k < surface)
                {
                    var full = new VerticalInfo { SurfaceHalfLevel = surface, Hhl = hhl, NeededLevels = new() }.FullHeight(k);
                    if (full.Where(float.IsFinite).DefaultIfEmpty(float.MaxValue).Min() > maxH + 200) break;
                }
            }
            var save = hhl.ToDictionary(kv => "hhl" + kv.Key, kv => kv.Value);
            save["meta"] = new float[] { surface, (float)(_utcNow() - Epoch).TotalDays };
            if (detailGround != null) save["hrground"] = detailGround;
            if (slopeHhl is { Count: > 0 } && _slopeWindow is { } sw0)
            {
                foreach (var (k, v) in slopeHhl) save["slz" + k] = v;
                // doubles as float pairs (hi + lo): the window must match the model grid exactly for LatLonWindow.Cut
                save["slwin"] = new[] { sw0.Lon0, sw0.Lat0, sw0.DLon, sw0.DLat, sw0.Ni, sw0.Nj }
                    .SelectMany(d => { float hi = (float)d; return new[] { hi, (float)(d - hi) }; }).ToArray();
            }
            _store.SaveStatic(key, save);
        }

        int topHalf = hhl.Keys.Min();
        var fullHeights = new Dictionary<int, float[]>();
        var vi = new VerticalInfo { SurfaceHalfLevel = surface, Hhl = hhl, NeededLevels = new() };
        for (int k = topHalf; k < surface; k++) fullHeights[k] = vi.FullHeight(k);
        int n = _opt.Grid.Nx * _opt.Grid.Ny;
        var ground = hhl[surface];
        bool Use(int c) => (mask == null || mask[c]) && float.IsFinite(ground[c]);

        // Candidate levels: thin the (dense near-ground) model levels to a minimum mean spacing above ground.
        // Downloads are the bottleneck and wind varies smoothly enough for ~250 m steps.
        var candidates = new List<int>(); // ordered from the ground upwards
        double lastAgl = double.NegativeInfinity;
        for (int k = surface - 1; k >= topHalf; k--)
        {
            double sum = 0; int cnt = 0;
            for (int c = 0; c < n; c++) if (Use(c)) { sum += fullHeights[k][c] - ground[c]; cnt++; }
            if (cnt == 0) break;
            double agl = sum / cnt;
            // Denser near the ground where the wind profile is strongly non-linear (boundary layer):
            // 40 % of the spacing at the surface, full spacing from 1000 m above ground.
            double spacing = _opt.MinLevelSpacing * Math.Clamp(lastAgl / 1000.0, 0.4, 1.0);
            if (candidates.Count == 0 || agl - lastAgl >= spacing || k == topHalf)
            {
                candidates.Add(k);
                lastAgl = agl;
            }
        }

        // For each cell and wind height take the candidate levels just below and just above.
        var needed = new SortedSet<int>();
        for (int c = 0; c < n; c++)
        {
            if (!Use(c)) continue;
            needed.Add(candidates[0]); // lowest level (fallback near the ground)
            foreach (var h in _opt.WindHeights)
            {
                if (h < ground[c]) continue;
                for (int q = 0; q < candidates.Count; q++)
                {
                    if (fullHeights[candidates[q]][c] >= h)
                    {
                        needed.Add(candidates[q]);
                        if (q > 0) needed.Add(candidates[q - 1]);
                        break;
                    }
                }
            }
        }
        // slope window: every full level from the ground up to the first one above SlopeSite.TopAmsl everywhere;
        // temperature (stability) on every second of them
        var slopeLevels = new List<int>();
        var slopeT = new HashSet<int>();
        if (slopeHhl is { Count: > 0 } && slopeHhl.ContainsKey(surface))
        {
            var probe = new VerticalInfo { SurfaceHalfLevel = surface, Hhl = hhl, NeededLevels = new(), SlopeHhl = slopeHhl };
            for (int k = surface - 1; k >= topHalf && slopeHhl.ContainsKey(k); k--)
            {
                slopeLevels.Add(k);
                if (probe.SlopeFullHeight(k).Where(float.IsFinite).DefaultIfEmpty(float.MaxValue).Min() > SlopeSite.TopAmsl) break;
            }
            for (int q = 0; q < slopeLevels.Count; q += 2) slopeT.Add(slopeLevels[q]);
            slopeT.Add(slopeLevels[^1]);
        }
        // meteogram: the wind levels (candidates) up to ProfileDetailAgl above the ground of the profile cells, above them
        // cloud cover every ~700 m up to ProfileTop
        var profLow = new List<int>();
        var profHigh = new List<int>();
        var pc = _profileCells.Where(Use).ToArray();
        if (pc.Length > 0)
        {
            double MeanAgl(int k) => pc.Average(c => fullHeights[k][c] - ground[c]);
            profLow.AddRange(candidates.Where(k => MeanAgl(k) <= _opt.ProfileDetailAgl));
            double last = profLow.Count > 0 ? MeanAgl(profLow[^1]) : 0;
            int lowest = profLow.Count > 0 ? profLow[^1] : surface;
            for (int k = lowest - 1; k >= topHalf; k--)
            {
                if (MeanAgl(k) - last < 700 && k != topHalf) continue;
                profHigh.Add(k);
                last = MeanAgl(k);
                if (pc.Min(c => fullHeights[k][c]) > _opt.ProfileTop) break;
            }
        }
        return new VerticalInfo
        {
            SurfaceHalfLevel = surface, Hhl = hhl, NeededLevels = needed.ToList(), DetailGround = detailGround,
            SlopeHhl = slopeLevels.Count > 0 ? slopeHhl : null, SlopeLevels = slopeLevels, SlopeTLevels = slopeT,
            ProfileLow = profLow, ProfileHigh = profHigh,
        };
    }

    /// <summary>The window of the ridge forecast on the ICON-D2 grid, fixed by the first ICON-D2 field seen.</summary>
    private LatLonWindow? SlopeWindowFor(LatLonGrid src)
    {
        lock (_windowLock) return _slopeWindow ??= LatLonWindow.ForBox(src, SlopeSite.West, SlopeSite.East, SlopeSite.South, SlopeSite.North);
    }

    /// <summary>The detail window (forecast area on the ICON-D2 grid), fixed by the first ICON-D2 field seen.</summary>
    private LatLonWindow? WindowFor(LatLonGrid src)
    {
        lock (_windowLock) return _detailWindow ??= LatLonWindow.Covering(src, _opt.Grid);
    }

    // ---- one forecast hour ---------------------------------------------------------------------------

    /// <param name="profiles">Download the meteogram profiles (false for ICON-EU edge hours without a meteogram point there).</param>
    private async Task<ForecastHour> BuildHourAsync(IconModel m, DateTime run, int lead, DateTime valid, VerticalInfo vi,
        bool profiles, Action tick, CancellationToken ct)
    {
        var fields = new ConcurrentDictionary<string, float[]>();
        var raw = new ConcurrentDictionary<string, LatLonGrid>();
        bool detail = _opt.KeepDetail && m.Directory == "icon-d2";
        // detail: the field cut out of the model grid without resampling (ICON-D2 only), stored as FieldNames.Detail(name)
        void Detail(string name, LatLonGrid g, Func<float, float> convert)
        {
            if (!detail || WindowFor(g) is not { } win) return;
            var d = win.Cut(g);
            for (int i = 0; i < d.Length; i++) d[i] = convert(d[i]);
            fields[FieldNames.Detail(name)] = d;
        }
        static float Same(float v) => v;
        static float Celsius(float v) => v - 273.15f;
        static float PositiveOrNaN(float v) => v > 0 ? v : float.NaN;
        async Task Single(string variable, int ld, Action<LatLonGrid> use)
        {
            use(await _grids.GetAsync(m, run, m.SingleLevelUrl(run, ld, variable), ct));
            tick();
        }

        async Task Optional(bool wanted, Func<Task> download)
        {
            if (!wanted)
            {
                tick();
                return;
            }
            try { await download(); }
            catch (Exception) when (!ct.IsCancellationRequested) { tick(); }
        }

        var tasks = new List<Task>
        {
            Single("clcl", lead, g => { fields[FieldNames.CloudLow] = _resampler.ResampleMean(g); Detail(FieldNames.CloudLow, g, Same); }),
            Single("clcm", lead, g => fields[FieldNames.CloudMid] = _resampler.ResampleMean(g)),
            Single("clch", lead, g => fields[FieldNames.CloudHigh] = _resampler.ResampleMean(g)),
            // ceiling: 16 000 m and more = no such cloud; a 5 km cell has a ceiling when at least 3 of its 9 sub-samples do.
            // Optional: without it only the cloud base layer is missing, the update must not fail because of it
            // (not in the archive of the regular grid at all – used only for validation, which does not need it)
            Optional(m.ArchiveRoot is null, () => Single("ceiling", lead, g =>
            {
                static bool Has(float v) => v < 15000;
                var mean = _resampler.ResampleMeanWhere(g, Has);
                var frac = _resampler.ResampleFraction(g, Has);
                for (int k = 0; k < mean.Length; k++)
                    if (!(frac[k] >= 0.3f)) mean[k] = float.NaN;
                fields[FieldNames.Ceiling] = mean;
            })),
            Single("u_10m", lead, g => fields[FieldNames.WindU10] = _resampler.Resample(g)),
            Single("v_10m", lead, g => fields[FieldNames.WindV10] = _resampler.Resample(g)),
            Single("t_2m", lead, g => { fields[FieldNames.Temperature2m] = KelvinToCelsius(_resampler.ResampleMean(g)); Detail(FieldNames.Temperature2m, g, Celsius); }),
            Single("ww", lead, g => raw["ww"] = g),
            Single("td_2m", lead, g => { fields[FieldNames.Dewpoint2m] = KelvinToCelsius(_resampler.ResampleMean(g)); Detail(FieldNames.Dewpoint2m, g, Celsius); }),
            Single("mh", lead, g => { fields[FieldNames.MixingHeight] = _resampler.ResampleMean(g); Detail(FieldNames.MixingHeight, g, Same); }),
            Single("cape_ml", lead, g => { fields[FieldNames.Cape] = _resampler.ResampleMean(g); Detail(FieldNames.Cape, g, Same); }),
            Single("htop_dc", lead, g =>
            {
                fields[FieldNames.DryConvTop] = _resampler.ResampleMeanWhere(g, v => v > 0);
                Detail(FieldNames.DryConvTop, g, PositiveOrNaN);
            }),
            Single(m.CloudBaseVariable, lead, g =>
            {
                fields[FieldNames.CuFraction] = _resampler.ResampleFraction(g, v => v > 0);
                fields[FieldNames.CuBase] = _resampler.ResampleMeanWhere(g, v => v > 0);
                Detail(FieldNames.CuFraction, g, v => v > 0 ? 1f : 0f);
                Detail(FieldNames.CuBase, g, PositiveOrNaN);
            }),
        };

        // Accumulated (tot_prec) and since-start averaged (radiation, heat flux) fields: the value of the previous hour is
        // derived from two consecutive steps. Resampled steps are cached so consecutive hours download each step once.
        async Task<(float[] Coarse, float[]? Detail)> Step(string variable, int ld)
        {
            if (ld <= 0) return (new float[_opt.Grid.Nx * _opt.Grid.Ny], detail && _detailWindow is { } w0 ? new float[w0.Count] : null);
            var key = (m.Directory, run, variable, ld);
            if (_accumulated.TryGetValue(key, out var cached)) return cached;
            var g = await _grids.GetAsync(m, run, m.SingleLevelUrl(run, ld, variable), ct);
            (float[] Coarse, float[]? Detail) a = (_resampler.ResampleMean(g), detail && WindowFor(g) is { } win ? win.Cut(g) : null);
            _accumulated[key] = a;
            tick();
            return a;
        }
        // Previous published step: 1 h back, beyond the hourly range of ICON-EU (+78 h) 3 h back.
        int prev = m.PreviousLead(lead);
        float span = lead - prev;
        static float[]? Combine(float[]? a1, float[]? a0, Func<float, float, float> f)
        {
            if (a1 is null || a0 is null || a1.Length != a0.Length) return null;
            var r = new float[a1.Length];
            for (int i = 0; i < r.Length; i++) r[i] = f(a1[i], a0[i]);
            return r;
        }
        // average since start -> mean over the previous step (both resolutions)
        async Task<(float[] Coarse, float[]? Detail)> HourlyMean(string variable)
        {
            var a1 = await Step(variable, lead);
            var a0 = await Step(variable, prev);
            Func<float, float, float> f = (x1, x0) => (x1 * lead - x0 * prev) / span;
            return (Combine(a1.Coarse, a0.Coarse, f)!, Combine(a1.Detail, a0.Detail, f));
        }
        // accumulated since start -> mean hourly rate over the previous step
        async Task<(float[] Coarse, float[]? Detail)> HourlySum(string variable)
        {
            var a1 = await Step(variable, lead);
            var a0 = await Step(variable, prev);
            Func<float, float, float> f = (x1, x0) => Math.Max(0, x1 - x0) / span;
            return (Combine(a1.Coarse, a0.Coarse, f)!, Combine(a1.Detail, a0.Detail, f));
        }
        var precTask = HourlySum("tot_prec");
        var pastTask = PastPrecipAsync();
        tasks.Add(pastTask);

        // rain of the last 24 / 48 h before the valid time: hours before the run start from the history, the rest from the run
        // (accumulated since the start, so two steps per window)
        async Task<(float[] P24, float[] P48, float[] Missing)> PastPrecipAsync()
        {
            int n = _opt.Grid.Nx * _opt.Grid.Ny;
            var cum = await Step("tot_prec", lead);
            var res = new List<float[]>();
            var missing = new float[2];
            foreach (var hours in new[] { 24, 48 })
            {
                var from = valid.AddHours(-hours);
                var sum = new float[n];
                for (var h = from; h < run && h < valid; h = h.AddHours(1))
                {
                    if (_history?.Get(h) is not { } ph) { missing[hours == 24 ? 0 : 1]++; continue; }
                    for (int k = 0; k < n; k++) sum[k] += ph[k];
                }
                if (valid > run)
                {
                    int ld = from > run ? PublishedLead(m, (int)Math.Round((from - run).TotalHours)) : 0;
                    var start = await Step("tot_prec", ld);
                    for (int k = 0; k < n; k++) sum[k] += Math.Max(0, cum.Coarse[k] - start.Coarse[k]);
                }
                res.Add(sum);
            }
            return (res[0], res[1], missing);
        }
        var dirTask = HourlyMean("aswdir_s");
        var difTask = HourlyMean("aswdifd_s");
        var shfTask = HourlyMean("ashfl_s");
        tasks.AddRange(new Task[] { precTask, dirTask, difTask, shfTask });

        // soil moisture index of the top 9 cm (computed on the model grid, then averaged over the land cells of each 5 km cell)
        var soilTask = Task.Run(async () =>
        {
            var typeTask = _soilType.GetOrAdd((m.Directory, run), _ => Task.Run(async () =>
                await _grids.GetAsync(m, run, m.TimeInvariantSurfaceUrl(run, "soiltyp"), ct), ct));
            var layers = await Task.WhenAll(Physics.SoilMoisture.LayerTopsCm.Select(async depth =>
            {
                var f = await _grids.GetAsync(m, run, m.SoilLevelUrl(run, lead, depth, "w_so"), ct);
                tick();
                return f;
            }));
            var type = await typeTask;
            var g = layers[0];
            var smi = Physics.SoilMoisture.Index(layers.Select(l => l.Values).ToList(), type.Values);
            fields[FieldNames.SoilMoisture] = _resampler.ResampleMeanWhere(new LatLonGrid(g.Ni, g.Nj, g.Lat0, g.Lon0, g.DLat, g.DLon, smi), float.IsFinite);
        }, ct);
        tasks.Add(soilTask);

        // meteogram profiles: model levels sampled at the profile cells (u, v of the wind levels cut from their downloads)
        var prof = new ConcurrentDictionary<(string, int), float[]>();
        var profLow = profiles && _profileCells.Length > 0 ? vi.ProfileLow.ToHashSet() : new HashSet<int>();
        float[]? ps = null;
        if (profiles && _profileCells.Length > 0 && vi.ProfileFiles > 0)
        {
            var downloads = vi.ProfileLow.SelectMany(l => new[] { ("t", l), ("qv", l), ("clc", l) })
                .Concat(vi.ProfileLow.Where(l => !vi.NeededLevels.Contains(l)).SelectMany(l => new[] { ("u", l), ("v", l) }))
                .Concat(vi.ProfileHigh.Select(l => ("clc", l)));
            foreach (var (cp, lv) in downloads)
                tasks.Add(Task.Run(async () =>
                {
                    prof[(cp, lv)] = _resampler.SampleCells(await _grids.GetAsync(m, run, m.ModelLevelUrl(run, lead, lv, cp), ct), _profileCells);
                    tick();
                }, ct));
            tasks.Add(Single("ps", lead, g => ps = _resampler.SampleCells(g, _profileCells)));
        }

        var ml = new ConcurrentDictionary<(string, int), float[]>();
        // the slope window keeps its levels in full resolution (cut out of the same downloads where possible)
        var slopeWin = vi.SlopeHhl != null ? _slopeWindow : null;
        var slope = new ConcurrentDictionary<(string, int), float[]>();
        var slopeLevels = slopeWin is null ? new HashSet<int>() : vi.SlopeLevels.ToHashSet();
        foreach (var level in vi.NeededLevels)
            foreach (var comp in new[] { "u", "v" })
            {
                int lv = level; string cp = comp;
                tasks.Add(Task.Run(async () =>
                {
                    var g = await _grids.GetAsync(m, run, m.ModelLevelUrl(run, lead, lv, cp), ct);
                    ml[(cp, lv)] = _resampler.Resample(g);
                    if (slopeLevels.Contains(lv)) slope[(cp, lv)] = slopeWin!.Cut(g);
                    if (profLow.Contains(lv)) prof[(cp, lv)] = _resampler.SampleCells(g, _profileCells); // true east/north
                    tick();
                }, ct));
            }
        if (slopeWin != null)
        {
            var extra = vi.SlopeLevels.Where(l => !vi.NeededLevels.Contains(l)).SelectMany(l => new[] { ("u", l), ("v", l) })
                .Concat(vi.SlopeTLevels.Select(l => ("t", l)));
            foreach (var (cp, lv) in extra)
                tasks.Add(Task.Run(async () =>
                {
                    slope[(cp, lv)] = slopeWin.Cut(await _grids.GetAsync(m, run, m.ModelLevelUrl(run, lead, lv, cp), ct));
                    tick();
                }, ct));
        }

        await Task.WhenAll(tasks);

        // Precipitation of the previous hour, area-averaged.
        var prec = precTask.Result.Coarse;
        fields[FieldNames.Precip] = prec;
        (fields[FieldNames.Precip24h], fields[FieldNames.Precip48h], fields[FieldNames.PrecipPastMissing]) = pastTask.Result;
        // Surface energy: radiation is positive downwards; DWD heat flux is positive downwards, so negate (upward = thermals).
        fields[FieldNames.RadDirect] = dirTask.Result.Coarse.Select(v => Math.Max(0, v)).ToArray();
        fields[FieldNames.RadDiffuse] = difTask.Result.Coarse.Select(v => Math.Max(0, v)).ToArray();
        fields[FieldNames.SensibleHeat] = shfTask.Result.Coarse.Select(v => -v).ToArray();
        fields[FieldNames.ModelTerrain] = (float[])vi.Hhl[vi.SurfaceHalfLevel].Clone();
        if (detail && shfTask.Result.Detail is { } shfD && dirTask.Result.Detail is { } dirD && difTask.Result.Detail is { } difD)
        {
            fields[FieldNames.Detail(FieldNames.RadDirect)] = dirD.Select(v => Math.Max(0, v)).ToArray();
            fields[FieldNames.Detail(FieldNames.RadDiffuse)] = difD.Select(v => Math.Max(0, v)).ToArray();
            fields[FieldNames.Detail(FieldNames.SensibleHeat)] = shfD.Select(v => -v).ToArray();
            if (vi.DetailGround is { } dg && dg.Length == shfD.Length) fields[FieldNames.Detail(FieldNames.ModelTerrain)] = (float[])dg.Clone();
        }

        // Convective weather from WW (significant weather, WMO 4677 subset used by ICON).
        var ww = raw["ww"];
        var showerFrac = _resampler.ResampleFraction(ww, v => (v >= 80 && v <= 90) || v >= 95);
        var thunder = _resampler.ResampleFraction(ww, v => v >= 95);
        var shower = new float[prec.Length];
        for (int i = 0; i < shower.Length; i++)
            shower[i] = float.IsNaN(prec[i]) ? float.NaN : (showerFrac[i] > 0 ? prec[i] : 0f);
        fields[FieldNames.ShowerPrecip] = shower;
        fields[FieldNames.Thunder] = thunder;
        if (detail && precTask.Result.Detail is { } precD && WindowFor(ww) is { } wwin)
        {
            var wwD = wwin.Cut(ww);
            var showerD = new float[wwD.Length];
            var thunderD = new float[wwD.Length];
            for (int i = 0; i < wwD.Length; i++)
            {
                float v = wwD[i];
                bool convective = (v >= 80 && v <= 90) || v >= 95;
                showerD[i] = float.IsNaN(precD[i]) ? float.NaN : convective ? precD[i] : 0f;
                thunderD[i] = v >= 95 ? 1f : 0f;
            }
            fields[FieldNames.Detail(FieldNames.ShowerPrecip)] = showerD;
            fields[FieldNames.Detail(FieldNames.Thunder)] = thunderD;
        }

        // Winds: rotate to map orientation, interpolate model levels to heights AMSL.
        var u10 = fields[FieldNames.WindU10]; var v10 = fields[FieldNames.WindV10];
        _resampler.RotateToMap(u10, v10);
        foreach (var lv in vi.NeededLevels) _resampler.RotateToMap(ml[("u", lv)], ml[("v", lv)]);
        foreach (var h in _opt.WindHeights)
        {
            var (u, v) = WindInterpolation.ToHeight(h, vi.NeededLevels, lv => vi.FullHeight(lv), lv => ml[("u", lv)], lv => ml[("v", lv)],
                vi.Hhl[vi.SurfaceHalfLevel]);
            fields[FieldNames.WindU(h)] = u;
            fields[FieldNames.WindV(h)] = v;
        }

        if (ps != null)
        {
            var levels = vi.ProfileLow.Concat(vi.ProfileHigh).ToList();
            var cells = _profileCells;
            var ground = vi.Hhl[vi.SurfaceHalfLevel];
            MeteogramProfile.Store(fields, cells, levels, lv => { var h = vi.FullHeight(lv); return cells.Select(c => h[c]).ToArray(); },
                (name, lv) => prof.GetValueOrDefault((name, lv)), cells.Select(c => ground[c]).ToArray(), ps);
        }

        // ridge forecast: model levels on the slope window (true east/north wind, as published on the lat/lon grid)
        if (slopeWin != null)
        {
            fields[SlopeSite.WindowField] = SlopeSite.Encode(slopeWin);
            for (int q = 0; q < vi.SlopeLevels.Count; q++)
            {
                int lv = vi.SlopeLevels[q];
                fields[SlopeSite.Z(q)] = vi.SlopeFullHeight(lv);
                fields[SlopeSite.U(q)] = slope[("u", lv)];
                fields[SlopeSite.V(q)] = slope[("v", lv)];
                if (slope.TryGetValue(("t", lv), out var t)) fields[SlopeSite.T(q)] = t;
            }
        }

        return new ForecastHour { ValidUtc = valid, Model = m.Name, RunUtc = run, Fields = new Dictionary<string, float[]>(fields) };
    }
}
