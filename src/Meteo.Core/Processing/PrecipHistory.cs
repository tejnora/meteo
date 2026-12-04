using System.Globalization;
using Meteo.Core.Dwd;
using Meteo.Core.Geo;
using Meteo.Core.Storage;

namespace Meteo.Core.Processing;

/// <summary>
/// Hourly precipitation of the past on the forecast grid, for the "rain of the last 24 / 48 h" fields.
/// Each past hour is taken from the shortest lead of a run that is still available (ICON-D2 with ICON-EU outside its
/// domain); ICON-D2 assimilates radar precipitation, so its first hours are close to the observed rain. The open-data
/// server keeps runs for about a day, so the hours are kept in the store (one static entry, the last
/// <see cref="KeepHours"/> hours) and only the missing ones are downloaded at the next update.
/// </summary>
internal sealed class PrecipHistory
{
    private const string StoreKey = "precip_history";
    public const int KeepHours = 72;
    /// <summary>Runs older than this before the hour are not searched (longer leads are no better than nothing).</summary>
    private const int MaxLead = 24;

    private readonly IForecastStore _store;
    private readonly DwdOpenDataClient _client;
    private readonly Resampler _resampler;
    private readonly IconGrids _grids;
    private readonly Dictionary<DateTime, float[]> _hours = new();
    private readonly Dictionary<(string, DateTime), bool> _runExists = new();
    private readonly Dictionary<(string, DateTime, int), Task<float[]>> _cumulative = new();

    public PrecipHistory(IForecastStore store, DwdOpenDataClient client, Resampler resampler, IconGrids grids)
    {
        _grids = grids;
        _store = store;
        _client = client;
        _resampler = resampler;
        if (store.LoadStatic(StoreKey) is { } saved)
            foreach (var (name, values) in saved)
                if (DateTime.TryParseExact(name, "yyyyMMddHH", CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t))
                    _hours[t] = values;
    }

    /// <summary>Precipitation (mm) during the hour starting at <paramref name="hourUtc"/>; null = not known.</summary>
    public float[]? Get(DateTime hourUtc) => _hours.GetValueOrDefault(hourUtc);

    /// <summary>
    /// Downloads the hours of [<paramref name="fromUtc"/>, <paramref name="toUtc"/>) that are not known yet, from the runs
    /// still on the server, and saves the history. Hours no run covers any more stay missing; errors only leave gaps.
    /// </summary>
    /// <param name="models">Sources in order of preference; cells a model does not cover (NaN) come from the next one.</param>
    public async Task UpdateAsync(IReadOnlyList<IconModel> models, DateTime fromUtc, DateTime toUtc, Action<string>? report, CancellationToken ct)
    {
        int added = 0;
        for (var h = fromUtc; h < toUtc; h = h.AddHours(1))
        {
            if (_hours.ContainsKey(h)) continue;
            float[]? combined = null;
            foreach (var m in models)
            {
                float[]? field;
                try { field = await HourFromModelAsync(m, h, ct); }
                catch (Exception e) when (e is not OperationCanceledException) { field = null; }
                if (field is null) continue;
                if (combined is null) combined = field;
                else for (int k = 0; k < combined.Length; k++) if (float.IsNaN(combined[k])) combined[k] = field[k];
                if (!combined.Any(float.IsNaN)) break;
            }
            if (combined is null) continue;
            _hours[h] = combined;
            added++;
            report?.Invoke($"Srážky minulých hodin: {h:dd.MM. HH} UTC");
        }

        foreach (var old in _hours.Keys.Where(t => t < toUtc.AddHours(-KeepHours)).ToList()) _hours.Remove(old);
        if (added > 0)
            _store.SaveStatic(StoreKey, _hours.ToDictionary(kv => kv.Key.ToString("yyyyMMddHH", CultureInfo.InvariantCulture), kv => kv.Value));
    }

    /// <summary>Precipitation of one hour from the newest run of the model that started before it and is still published.</summary>
    private async Task<float[]?> HourFromModelAsync(IconModel m, DateTime hourUtc, CancellationToken ct)
    {
        var run = new DateTime(hourUtc.Year, hourUtc.Month, hourUtc.Day, hourUtc.Hour / m.RunInterval * m.RunInterval, 0, 0, DateTimeKind.Utc);
        for (; hourUtc + TimeSpan.FromHours(1) - run <= TimeSpan.FromHours(MaxLead); run = run.AddHours(-m.RunInterval))
        {
            int lead = (int)(hourUtc - run).TotalHours + 1; // tot_prec at lead L = rain since the run start up to run + L
            if (!m.HasLead(lead) || lead > m.MaxHourlyLead) continue;
            if (!await RunExistsAsync(m, run, ct)) continue;
            var a1 = await CumulativeAsync(m, run, lead, ct);
            var a0 = await CumulativeAsync(m, run, lead - 1, ct);
            var r = new float[a1.Length];
            for (int k = 0; k < r.Length; k++) r[k] = Math.Max(0, a1[k] - a0[k]);
            return r;
        }
        return null;
    }

    private async Task<bool> RunExistsAsync(IconModel m, DateTime run, CancellationToken ct)
    {
        if (_runExists.TryGetValue((m.Name, run), out var e)) return e;
        // the last file needed from a run is at most MaxLead; a run on the server has all its files published
        e = await _client.ExistsAsync(m.SingleLevelUrl(run, Math.Min(MaxLead, m.MaxHourlyLead), "tot_prec"), ct);
        _runExists[(m.Name, run)] = e;
        return e;
    }

    private Task<float[]> CumulativeAsync(IconModel m, DateTime run, int lead, CancellationToken ct)
    {
        var key = (m.Name, run, lead);
        if (!_cumulative.TryGetValue(key, out var t))
        {
            t = lead <= 0
                ? Task.FromResult(new float[_resampler.Grid.Nx * _resampler.Grid.Ny])
                : LoadAsync();
            _cumulative[key] = t;
        }
        return t;

        async Task<float[]> LoadAsync()
        {
            return _resampler.ResampleMean(await _grids.GetAsync(m, run, m.SingleLevelUrl(run, lead, "tot_prec"), ct));
        }
    }
}
