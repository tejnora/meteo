using Meteo.Core;
using Meteo.Core.Model;

namespace Meteo.Api.Forecast;

/// <summary>State of the background forecast update, as shown in the client's status bar.</summary>
public sealed record UpdateState(bool Running, string Message, double Progress, DateTime? LastSuccessUtc, string? LastError);

/// <summary>Application-wide owner of the <see cref="ForecastService"/> (one forecast shared by all users).</summary>
public sealed class ForecastHost : IDisposable
{
    private readonly ILogger<ForecastHost> _log;
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private volatile UpdateState _state = new(false, "", 0, null, null);
    private long _version;

    public ForecastHost(IConfiguration config, ILogger<ForecastHost> log)
    {
        _log = log;
        var cache = config["Forecast:CacheDirectory"];
        Service = new ForecastService(string.IsNullOrWhiteSpace(cache) ? new ForecastOptions() : new ForecastOptions { CacheDirectory = cache });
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

    /// <summary>Downloads and processes the latest model runs. Returns false when an update is already running.</summary>
    public async Task<bool> UpdateAsync(CancellationToken ct)
    {
        if (!await _updateLock.WaitAsync(0, ct)) return false;
        try
        {
            _state = _state with { Running = true, Message = "Připojuji se k DWD…", Progress = 0, LastError = null };
            var progress = new Progress<ForecastProgress>(p =>
                _state = _state with { Message = p.Message, Progress = p.Total > 1 ? (double)p.Done / p.Total : 0 });
            await Task.Run(() => Service.UpdateAsync(progress, ct), ct);
            Interlocked.Increment(ref _version);
            _state = new UpdateState(false, "", 1, DateTime.UtcNow, null);
            return true;
        }
        catch (OperationCanceledException)
        {
            _state = _state with { Running = false, Message = "Aktualizace zrušena." };
            throw;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Forecast update failed");
            _state = _state with { Running = false, Message = "", LastError = ex.Message };
            return false;
        }
        finally
        {
            _updateLock.Release();
        }
    }

    public void Dispose()
    {
        Service.Dispose();
        _updateLock.Dispose();
    }
}
