using Meteo.Api.Cqrs;
using Meteo.Core.Geo;
using Meteo.Core.Vector;

namespace Meteo.Api.Forecast.Queries;

/// <summary>Text readout of the layer value at a point – the same text the WPF viewer shows under the cursor.</summary>
public sealed record DescribePointQuery(LayerKind Kind, DateOnly Day, int Hour, double Lat, double Lon) : IQuery<PointDto>;

public sealed record PointDto(double Lat, double Lon, string? Text);

internal sealed class DescribePointHandler(ForecastHost host) : IQueryHandler<DescribePointQuery, PointDto>
{
    public Task<PointDto> HandleAsync(DescribePointQuery q, CancellationToken ct)
    {
        var (x, y) = UtmProjection.Zone33.Forward(q.Lon, q.Lat);
        var g = host.Service.Options.Grid;
        bool inside = x >= g.X0 && x <= g.X1 && y >= g.Y0 && y <= g.Y1;
        string? text = inside ? host.Service.DescribePoint(q.Kind, q.Day, q.Hour, x, y) : null;
        return Task.FromResult(new PointDto(q.Lat, q.Lon, text));
    }
}
