using Meteo.Api.Cqrs;
using Meteo.Core.Vector;
using Microsoft.Extensions.Caching.Memory;

namespace Meteo.Api.Forecast.Queries;

/// <summary>A forecast layer as JSON (header + GeoJSON features); null when there is no data for that day and hour.</summary>
public sealed record GetLayerQuery(LayerKind Kind, DateOnly Day, int Hour) : IQuery<byte[]?>;

internal sealed class GetLayerHandler(ForecastHost host, IMemoryCache cache) : IQueryHandler<GetLayerQuery, byte[]?>
{
    public Task<byte[]?> HandleAsync(GetLayerQuery q, CancellationToken ct)
    {
        var svc = host.Service;
        // daily layers do not depend on the hour – any hour of the day gives the same layer
        int hour = q.Kind.IsDaily ? svc.GetHours(q.Day).DefaultIfEmpty(-1).First() : q.Hour;
        var key = (host.Version, q.Kind, q.Day, hour);
        if (cache.TryGetValue(key, out byte[]? json)) return Task.FromResult(json);

        return Task.Run(() =>
        {
            var layer = svc.GetLayer(q.Kind, q.Day, hour);
            if (layer is null) return null;
            var bytes = LayerJson.Layer(layer);
            cache.Set(key, bytes, new MemoryCacheEntryOptions { Size = bytes.Length, SlidingExpiration = TimeSpan.FromHours(6) });
            return bytes;
        }, ct);
    }
}
