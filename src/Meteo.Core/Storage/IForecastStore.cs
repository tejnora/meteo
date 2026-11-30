using Meteo.Core.Model;

namespace Meteo.Core.Storage;

/// <summary>Persistence of the processed forecast (the current run only) and of time-invariant model fields.</summary>
public interface IForecastStore
{
    /// <summary>Replaces the stored forecast.</summary>
    void Save(ForecastRun run);

    /// <summary>The stored forecast, or null when there is none.</summary>
    ForecastRun? Load();

    /// <summary>Time-invariant fields (e.g. resampled model level heights) by key; null when not stored.</summary>
    Dictionary<string, float[]>? LoadStatic(string key);

    void SaveStatic(string key, Dictionary<string, float[]> fields);
}
