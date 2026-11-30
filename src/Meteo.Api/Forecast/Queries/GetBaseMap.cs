using Meteo.Api.Cqrs;

namespace Meteo.Api.Forecast.Queries;

/// <summary>Relief and borders (vector, WGS84) – independent of the forecast, built once.</summary>
public sealed record GetBaseMapQuery : IQuery<byte[]>;

internal sealed class GetBaseMapHandler(ForecastHost host) : IQueryHandler<GetBaseMapQuery, byte[]>
{
    public Task<byte[]> HandleAsync(GetBaseMapQuery query, CancellationToken ct) => host.BaseMapJson.WaitAsync(ct);
}
