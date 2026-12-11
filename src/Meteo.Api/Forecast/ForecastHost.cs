using Meteo.Api.Admin;
using Meteo.Api.Storage;
using Meteo.Core;
using Meteo.Core.Model;

namespace Meteo.Api.Forecast;

/// <summary>State of the background forecast update, as shown in the client's status bar.</summary>
public sealed record UpdateState(bool Running, string Message, double Progress, DateTime? LastSuccessUtc, string? LastError)
{
    /// <summary>Start of the running update (null when idle).</summary>
    public DateTime? StartedUtc { get; init; }
    public string? Trigger { get; init; }
}

/// <summary>Application-wide owner of the <see cref="ForecastService"/> (one forecast shared by all users).</summary>
public sealed class ForecastHost : IDisposable
{
    private readonly ILogger<ForecastHost> _log;
    private readonly AdminStore _store;
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private volatile UpdateState _state = new(false, "", 0, null, null);
    // starts at the time of the server start (seconds), so that a restart (e.g. a new release with changed layers) never
    // reuses a version – browsers keep layers of one version for an hour (?v= in the URL)
    private long _version = DateTimeOffset.UtcNow.ToUnixTimeSeconds() * 1000;

    public ForecastHost(BtdbForecastStore forecastStore, AdminStore store, MeteoDb db, IConfiguration config, ILogger<ForecastHost> log)
    {
        _log = log;
        _store = store;
        var defaults = new ForecastOptions();
        var options = new ForecastOptions
        {
            // meteogram profiles at the aerodromes known at the start of each update
            ProfilePoints = () => db.Read(tr => tr.GetRelation<IAerodromeTable>().ListById().Select(a => (a.Lat, a.Lon)).ToList()),
            // a smaller forecast for test instances (e.g. Forecast:Days=1, Forecast:DayStartHour=10, Forecast:DayEndHour=13)
            Days = config.GetValue("Forecast:Days", defaults.Days),
            DayStartHour = config.GetValue("Forecast:DayStartHour", defaults.DayStartHour),
            DayEndHour = config.GetValue("Forecast:DayEndHour", defaults.DayEndHour),
            MaxParallelDownloads = config.GetValue("Forecast:MaxParallelDownloads", defaults.MaxParallelDownloads),
        };
        Service = new ForecastService(options, forecastStore);
        _baseMap = new Lazy<Task<byte[]>>(() => Task.Run(() => LayerJson.BaseMap(Service.GetRelief(), Service.GetBorders())));
    }

    private readonly Lazy<Task<byte[]>> _baseMap;

    public ForecastService Service { get; }

    /// <summary>Relief + borders as JSON (built once, independent of the forecast).</summary>
    public Task<byte[]> BaseMapJson => _baseMap.Value;
    public UpdateState State => _state;

    /// <summary>Changes whenever a new forecast is loaded – part of every cache key and ETag.</summary>
    public long Version => Interlocked.Read(ref _version);

    public bool LoadCached()
    {
        bool ok = Service.LoadCached();
        if (ok) Interlocked.Increment(ref _version);
        return ok;
    }

    public bool IsUpdating => _state.Running;

    /// <summary>
    /// Downloads and processes the latest model runs and records the run in the update history.
    /// <paramref name="trigger"/> says who started it ("plán", "start", "ručně: admin"). Returns null when an update is
    /// already running, otherwise whether it succeeded.
    /// </summary>
    public async Task<bool?> UpdateAsync(string trigger, CancellationToken ct)
    {
        if (!await _updateLock.WaitAsync(0, ct)) return null;
        var start = DateTime.UtcNow;
        try
        {
            _state = _state with { Running = true, Message = "Připojuji se k DWD…", Progress = 0, LastError = null, StartedUtc = start, Trigger = trigger };
            var progress = new Progress<ForecastProgress>(p =>
                _state = _state with { Message = p.Message, Progress = p.Total > 1 ? (double)p.Done / p.Total : 0 });
            await Task.Run(() => Service.UpdateAsync(progress, ct), ct);
            Interlocked.Increment(ref _version);
            var end = DateTime.UtcNow;
            _state = new UpdateState(false, "", 1, end, null);
            _store.AddHistory(new UpdateRecord(start, end, true, null, trigger, ModelRuns()));
            _log.LogInformation("Forecast updated in {Duration:0} s ({Trigger})", (end - start).TotalSeconds, trigger);
            return true;
        }
        catch (OperationCanceledException)
        {
            _state = _state with { Running = false, Message = "Aktualizace zrušena.", StartedUtc = null, Trigger = null };
            _store.AddHistory(new UpdateRecord(start, DateTime.UtcNow, false, "zrušeno", trigger, null));
            throw;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Forecast update failed");
            _state = _state with { Running = false, Message = "", LastError = ex.Message, StartedUtc = null, Trigger = null };
            _store.AddHistory(new UpdateRecord(start, DateTime.UtcNow, false, ex.Message, trigger, null));
            return false;
        }
        finally
        {
            _updateLock.Release();
        }
    }

    /// <summary>"ICON-D2 26.11. 03 UTC, ICON-EU 26.11. 00 UTC" of the current forecast.</summary>
    public string? ModelRuns() =>
        Service.Current is { } run
            ? string.Join(", ", run.Hours.GroupBy(h => (h.Model, h.RunUtc)).Select(g => $"{g.Key.Model} {g.Key.RunUtc:d.M. HH} UTC"))
            : null;

    public void Dispose()
    {
        Service.Dispose();
        _updateLock.Dispose();
    }
}
