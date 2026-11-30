// Web API of the glider forecast: serves the forecast of Meteo.Core as vector layers (GeoJSON, WGS84) to the React client.
// Reads are queries, the forecast update is a command (see Cqrs/). Public read-only access; the manual update endpoint
// is enabled only when Admin:UpdateKey is configured.
using System.Globalization;
using System.IO.Compression;
using Meteo.Api.Cqrs;
using Meteo.Api.Forecast;
using Meteo.Api.Forecast.Commands;
using Meteo.Api.Forecast.Queries;
using Microsoft.AspNetCore.ResponseCompression;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<ForecastHost>();
builder.Services.AddHostedService<ForecastUpdateWorker>();
builder.Services.AddCqrs(typeof(Program).Assembly);
// serialised layers: ~1 GB budget (sizes are in bytes)
builder.Services.AddMemoryCache(o => o.SizeLimit = builder.Configuration.GetValue("Forecast:LayerCacheBytes", 1L << 30));
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<BrotliCompressionProvider>();
    o.Providers.Add<GzipCompressionProvider>();
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

var app = builder.Build();

app.UseResponseCompression();
app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");

api.MapGet("/forecast", (IDispatcher d, HttpContext http, CancellationToken ct) =>
{
    http.Response.Headers.CacheControl = "no-cache";
    return d.QueryAsync(new GetForecastInfoQuery(), ct);
});

api.MapGet("/basemap", async (IDispatcher d, HttpContext http, CancellationToken ct) =>
{
    http.Response.Headers.CacheControl = "public, max-age=86400";
    return Results.Bytes(await d.QueryAsync(new GetBaseMapQuery(), ct), "application/json");
});

// ?v=<forecast version> makes the URL immutable for one forecast, so browsers may cache it
api.MapGet("/layers/{id}", async (string id, string day, int? hour, long? v, IDispatcher d, ForecastHost host, HttpContext http, CancellationToken ct) =>
{
    if (!LayerCatalog.TryParse(id, out var kind)) return Results.NotFound();
    if (!TryParseDay(day, out var date)) return Results.BadRequest("day=yyyy-MM-dd");
    var json = await d.QueryAsync(new GetLayerQuery(kind, date, hour ?? 12), ct);
    if (json is null) return Results.NotFound();
    http.Response.Headers.CacheControl = v == host.Version ? "public, max-age=3600" : "no-cache";
    return Results.Bytes(json, "application/json");
});

api.MapGet("/point", async (string layer, string day, int hour, double lat, double lon, IDispatcher d, CancellationToken ct) =>
{
    if (!LayerCatalog.TryParse(layer, out var kind)) return Results.NotFound();
    if (!TryParseDay(day, out var date)) return Results.BadRequest("day=yyyy-MM-dd");
    return Results.Ok(await d.QueryAsync(new DescribePointQuery(kind, date, hour, lat, lon), ct));
});

api.MapPost("/forecast/update", (HttpContext http, IDispatcher d, IConfiguration config, IHostApplicationLifetime life) =>
{
    var key = config["Admin:UpdateKey"];
    if (string.IsNullOrEmpty(key)) return Results.NotFound();
    if (http.Request.Headers["X-Admin-Key"] != key) return Results.Unauthorized();
    // runs in the background; progress is reported by GET /api/forecast
    _ = d.SendAsync(new UpdateForecastCommand(), life.ApplicationStopping);
    return Results.Accepted("/api/forecast");
});

app.MapFallbackToFile("index.html");
app.Run();

static bool TryParseDay(string s, out DateOnly day) =>
    DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

public partial class Program;
