using System.Globalization;
using Meteo.Api.Cqrs;
using Meteo.Core.Geo;

namespace Meteo.Api.Forecast.Queries;

public sealed record GetForecastInfoQuery : IQuery<ForecastInfoDto>;

public sealed record ForecastInfoDto(
    long Version, DateTime? CreatedUtc, IReadOnlyList<ModelRunDto> Models, IReadOnlyList<DayDto> Days,
    IReadOnlyList<LayerDto> Layers, double[] Bounds, double[] InnerBounds, UpdateState Update, string AppVersion);

public sealed record ModelRunDto(string Model, DateTime RunUtc);
public sealed record DayDto(DateOnly Date, string Label, IReadOnlyList<int> Hours);
public sealed record LayerDto(string Id, string Name, string Group, bool Daily);

internal sealed class GetForecastInfoHandler(ForecastHost host) : IQueryHandler<GetForecastInfoQuery, ForecastInfoDto>
{
    private static readonly CultureInfo Cz = CultureInfo.GetCultureInfo("cs-CZ");

    public Task<ForecastInfoDto> HandleAsync(GetForecastInfoQuery query, CancellationToken ct)
    {
        var svc = host.Service;
        var run = svc.Current;
        var models = run?.Hours.GroupBy(h => (h.Model, h.RunUtc)).Select(g => new ModelRunDto(g.Key.Model, g.Key.RunUtc)).ToList()
                     ?? new List<ModelRunDto>();
        var days = svc.AvailableDays.Select(d => new DayDto(d, d.ToString("ddd d. M.", Cz), svc.GetHours(d))).ToList();
        var layers = svc.AvailableLayers.Select(k =>
        {
            var (name, group) = LayerCatalog.Describe(k);
            return new LayerDto(LayerCatalog.Id(k), name, group, k.IsDaily);
        }).ToList();
        return Task.FromResult(new ForecastInfoDto(host.Version, run?.CreatedUtc, models, days, layers, Bounds(svc.Options.Grid), InnerBounds(svc.Options.Grid), host.State, AppInfo.Version));
    }

    /// <summary>WGS84 bounding box [west, south, east, north] of the forecast grid.</summary>
    private static double[] Bounds(GridDefinition g)
    {
        var corners = new[] { (g.X0, g.Y0), (g.X1, g.Y0), (g.X0, g.Y1), (g.X1, g.Y1) }
            .Select(c => UtmProjection.Zone33.Inverse(c.Item1, c.Item2)).ToList();
        return [corners.Min(c => c.Lon), corners.Min(c => c.Lat), corners.Max(c => c.Lon), corners.Max(c => c.Lat)];
    }

    /// <summary>
    /// Largest WGS84 box [west, south, east, north] inside the grid. The UTM rectangle is skewed in lon/lat (meridian
    /// convergence), so the client zooms to this box at start to fill the view with data.
    /// </summary>
    internal static double[] InnerBounds(GridDefinition g)
    {
        const int n = 64;
        IEnumerable<(double Lon, double Lat)> Edge(double x0, double y0, double x1, double y1) =>
            Enumerable.Range(0, n + 1).Select(i => UtmProjection.Zone33.Inverse(x0 + (x1 - x0) * i / n, y0 + (y1 - y0) * i / n));
        return
        [
            Edge(g.X0, g.Y0, g.X0, g.Y1).Max(c => c.Lon), // west edge: its easternmost point
            Edge(g.X0, g.Y0, g.X1, g.Y0).Max(c => c.Lat), // south edge: its northernmost point
            Edge(g.X1, g.Y0, g.X1, g.Y1).Min(c => c.Lon),
            Edge(g.X0, g.Y1, g.X1, g.Y1).Min(c => c.Lat),
        ];
    }
}
