using System.Collections.Concurrent;
using Meteo.Core.Geo;
using Meteo.Core.Grib;

namespace Meteo.Core.Dwd;

/// <summary>
/// Turns downloaded ICON fields into regular lat/lon grids: native-grid fields (DWD open data) are mapped onto the
/// former regular grid over the forecast area (<see cref="NativeRegridder"/>), regular fields (archive) are used as
/// they are. The cell positions (CLAT/CLON) are downloaded once per model and process.
/// </summary>
public sealed class IconGrids(DwdOpenDataClient client, GridDefinition area)
{
    /// <summary>Margin around the forecast area (degrees): room for the windows and the wind/precipitation edges.</summary>
    public const double MarginDeg = 0.6;

    private static readonly ConcurrentDictionary<string, Lazy<Task<NativeRegridder>>> Cache = new();
    private readonly (double West, double East, double South, double North) _box = NativeRegridder.BoxOf(area, MarginDeg);

    /// <summary>Downloads a field and returns it on a regular lat/lon grid.</summary>
    public async Task<LatLonGrid> GetAsync(IconModel model, DateTime runUtc, string url, CancellationToken ct) =>
        await ToGridAsync(model, runUtc, await client.GetFieldAsync(url, ct), ct);

    public async Task<LatLonGrid> ToGridAsync(IconModel model, DateTime runUtc, Grib2Field field, CancellationToken ct)
    {
        if (!field.Unstructured) return LatLonGrid.FromGrib(field);
        var key = $"{model.Directory}|{field.Ni}|{_box.West:0.###},{_box.East:0.###},{_box.South:0.###},{_box.North:0.###}";
        var lazy = Cache.GetOrAdd(key, _ => new Lazy<Task<NativeRegridder>>(() => BuildAsync(model, runUtc, field.Ni)));
        try
        {
            return (await lazy.Value.WaitAsync(ct)).ToGrid(field);
        }
        catch (Exception) when (lazy.Value.IsFaulted)
        {
            Cache.TryRemove(key, out _); // a failed download is tried again next time
            throw;
        }
    }

    private async Task<NativeRegridder> BuildAsync(IconModel model, DateTime runUtc, int cells)
    {
        // not tied to one caller's cancellation: the result is shared
        var lat = await client.GetFieldAsync(model.CellCoordinateUrl(runUtc, "clat"), CancellationToken.None);
        var lon = await client.GetFieldAsync(model.CellCoordinateUrl(runUtc, "clon"), CancellationToken.None);
        if (lat.Ni != cells || lon.Ni != cells)
            throw new InvalidDataException($"{model.Name}: CLAT/CLON have {lat.Ni}/{lon.Ni} cells, the fields {cells}.");
        return await Task.Run(() => new NativeRegridder(lat.Values, lon.Values, _box, model.RegularStep, model.MaxCellDistanceKm));
    }
}
