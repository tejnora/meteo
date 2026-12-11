using System.Text.Encodings.Web;
using System.Text.Json;
using Meteo.Api.Cqrs;
using Meteo.Api.Storage;
using Meteo.Core.Model;

namespace Meteo.Api.Forecast.Queries;

/// <summary>Meteogram of an aerodrome for a local day as JSON; null = unknown aerodrome or no forecast for the day.</summary>
public sealed record GetMeteogramQuery(string Icao, DateOnly Day) : IQuery<byte[]?>;

internal sealed class GetMeteogramHandler(ForecastHost host, MeteoDb db) : IQueryHandler<GetMeteogramQuery, byte[]?>
{
    private static readonly JsonWriterOptions Writer = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public Task<byte[]?> HandleAsync(GetMeteogramQuery q, CancellationToken ct)
    {
        var ad = db.Read(tr => tr.GetRelation<IAerodromeTable>().ListById()
            .FirstOrDefault(a => string.Equals(a.Icao, q.Icao, StringComparison.OrdinalIgnoreCase)));
        if (ad is null) return Task.FromResult<byte[]?>(null);
        var hours = host.Service.GetMeteogram(ad.Lat, ad.Lon, q.Day);
        if (hours is null) return Task.FromResult<byte[]?>(null);
        return Task.FromResult<byte[]?>(ToJson(ad, q.Day, hours));
    }

    internal static byte[] ToJson(AerodromeRow ad, DateOnly day, IReadOnlyList<MeteogramHour> hours)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Writer))
        {
            // NaN is not JSON: null instead
            void N(string name, float v, int digits = 1)
            {
                if (float.IsFinite(v)) w.WriteNumber(name, Math.Round((double)v, digits));
                else w.WriteNull(name);
            }
            void Array(string name, IEnumerable<float> values, int digits)
            {
                w.WriteStartArray(name);
                foreach (var v in values)
                    if (float.IsFinite(v)) w.WriteNumberValue(Math.Round((double)v, digits));
                    else w.WriteNullValue();
                w.WriteEndArray();
            }

            w.WriteStartObject();
            w.WriteString("icao", ad.Icao);
            w.WriteString("name", ad.Name);
            if (ad.ElevationM is { } elev) w.WriteNumber("elevationM", Math.Round(elev));
            w.WriteNumber("lat", Math.Round(ad.Lat, 5));
            w.WriteNumber("lon", Math.Round(ad.Lon, 5));
            w.WriteString("day", day.ToString("yyyy-MM-dd"));
            w.WriteBoolean("profiles", hours.Any(h => h.Levels.Length > 0));
            w.WriteStartArray("hours");
            foreach (var h in hours)
            {
                w.WriteStartObject();
                w.WriteNumber("hour", h.LocalHour);
                w.WriteString("model", h.Model);
                w.WriteString("runUtc", h.RunUtc);
                N("modelTerrain", h.ModelTerrain, 0);
                w.WriteStartObject("levels");
                Array("z", h.Levels.Select(l => l.Z), 0);
                Array("t", h.Levels.Select(l => l.T), 1);
                Array("rh", h.Levels.Select(l => l.Rh), 0);
                Array("clc", h.Levels.Select(l => l.Clc), 0);
                Array("u", h.Levels.Select(l => l.U), 1);
                Array("v", h.Levels.Select(l => l.V), 1);
                w.WriteEndObject();
                N("t2m", h.Temperature2m);
                N("td2m", h.Dewpoint2m);
                N("precip", h.Precip, 2);
                N("shower", h.Shower, 2);
                N("thunder", h.Thunder, 2);
                N("cloudLow", h.CloudLow, 0);
                N("cloudMid", h.CloudMid, 0);
                N("cloudHigh", h.CloudHigh, 0);
                N("u10", h.Wind10U);
                N("v10", h.Wind10V);
                N("wStar", h.WStar);
                N("thermalTop", h.ThermalTop, 0);
                N("cloudBase", h.CloudBase, 0);
                N("ceiling", h.Ceiling, 0);
                N("cumulusCover", h.CumulusCover, 2);
                N("quality", h.Quality);
                N("climb", h.Climb);
                N("overdevelopment", h.Overdevelopment, 2);
                N("storm", h.Storm, 2);
                N("terrain", h.Terrain, 0);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return ms.ToArray();
    }
}
