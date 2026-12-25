// Web API of the glider forecast: serves the forecast of Meteo.Core as vector layers (GeoJSON, WGS84) to the React client.
// Reads are queries, changes are commands (see Cqrs/). The forecast is public and read-only; /admin (cookie login)
// manages users, the update schedule and manual updates (see Admin/).
using System.Globalization;
using System.IO.Compression;
using Meteo.Api.Admin;
using Meteo.Api.Aerodromes;
using Meteo.Api.Airspaces;
using Meteo.Api.Cqrs;
using Meteo.Api.Forecast;
using Meteo.Api.Forecast.Queries;
using Meteo.Api.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.ResponseCompression;

var builder = WebApplication.CreateBuilder(args);

// all persistent server data (forecast, users, schedule, history, cookie keys) in one BTDB database
builder.Services.AddSingleton(sp =>
{
    var db = MeteoDb.FromConfiguration(builder.Configuration);
    LegacyImport.Run(db, builder.Configuration, sp.GetRequiredService<ILoggerFactory>().CreateLogger("Meteo.Storage"));
    return db;
});
builder.Services.AddSingleton<BtdbForecastStore>();
builder.Services.AddDataProtection().SetApplicationName("Meteo");
builder.Services.AddOptions<KeyManagementOptions>().Configure<MeteoDb>((o, db) => o.XmlRepository = new BtdbXmlRepository(db));
builder.Services.AddAdmin();
builder.Services.AddSingleton<AerodromeImporter>();
builder.Services.AddHostedService<AerodromeImportWorker>();
builder.Services.AddSingleton<AirspaceService>();
builder.Services.AddSingleton<Meteo.Api.Turnpoints.TurnpointService>();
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
var staticFiles = new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        // files of the build have the hash of their content in the name; the page, the service worker and the manifest
        // must be revalidated every time, otherwise a new release would reach the installed app late
        var path = ctx.Context.Request.Path.Value ?? "";
        ctx.Context.Response.Headers.CacheControl = path.StartsWith("/assets/", StringComparison.Ordinal)
            ? "public, max-age=31536000, immutable"
            : "no-cache";
    },
};
app.UseStaticFiles(staticFiles);
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

var api = app.MapGroup("/api");

api.MapGet("/forecast", (IDispatcher d, HttpContext http, CancellationToken ct) =>
{
    http.Response.Headers.CacheControl = "no-cache";
    return d.QueryAsync(new GetForecastInfoQuery(), ct);
});

// the base map is built into the server: it changes only with a new release (ETag = the build of the server)
var baseMapEtag = $"\"{typeof(Program).Assembly.ManifestModule.ModuleVersionId:N}\"";
api.MapGet("/basemap", async (IDispatcher d, HttpContext http, CancellationToken ct) =>
{
    http.Response.Headers.CacheControl = "no-cache";
    http.Response.Headers.ETag = baseMapEtag;
    if (http.Request.Headers.IfNoneMatch == baseMapEtag) return Results.StatusCode(StatusCodes.Status304NotModified);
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

// meteogram of an aerodrome for a local day (?v=<forecast version> makes it cacheable like the layers)
api.MapGet("/meteogram/{icao}", async (string icao, string day, long? v, IDispatcher d, ForecastHost host, HttpContext http, CancellationToken ct) =>
{
    if (!TryParseDay(day, out var date)) return Results.BadRequest("day=yyyy-MM-dd");
    var json = await d.QueryAsync(new GetMeteogramQuery(icao, date), ct);
    if (json is null) return Results.NotFound();
    http.Response.Headers.CacheControl = v == host.Version ? "public, max-age=3600" : "no-cache";
    return Results.Bytes(json, "application/json");
});

// aerodromes of the Czech AIP (imported in the administration / every AIRAC cycle)
api.MapGet("/aerodromes", async (IDispatcher d, AerodromeImporter importer, HttpContext http, CancellationToken ct) =>
{
    // revalidated on every load (ETag = time of the import): a new import shows at once, unchanged data cost a 304
    var state = importer.State;
    var etag = $"\"{state.ImportedUtc?.Ticks ?? 0}-{state.Count}\"";
    http.Response.Headers.CacheControl = "no-cache";
    http.Response.Headers.ETag = etag;
    if (http.Request.Headers.IfNoneMatch == etag) return Results.StatusCode(StatusCodes.Status304NotModified);
    return Results.Bytes(await d.QueryAsync(new GetAerodromesQuery(), ct), "application/geo+json");
});

// airspace outlines from the OpenAir file uploaded in the administration (filtered by its height limit)
api.MapGet("/airspaces", async (IDispatcher d, HttpContext http, CancellationToken ct) =>
{
    var (json, etag) = await d.QueryAsync(new GetAirspacesQuery(), ct);
    http.Response.Headers.CacheControl = "no-cache";
    http.Response.Headers.ETag = etag;
    if (http.Request.Headers.IfNoneMatch == etag) return Results.StatusCode(StatusCodes.Status304NotModified);
    return Results.Bytes(json, "application/geo+json");
});

// turn points (uploaded in the administration): /turnpoints of the ridge forecast, /mappoints general ones
foreach (var (path, set) in new[] { ("/turnpoints", Meteo.Api.Turnpoints.TurnpointSet.Slope), ("/mappoints", Meteo.Api.Turnpoints.TurnpointSet.Map) })
    api.MapGet(path, async (IDispatcher d, HttpContext http, CancellationToken ct) =>
    {
        var (json, etag) = await d.QueryAsync(new Meteo.Api.Turnpoints.GetTurnpointsQuery(set), ct);
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers.ETag = etag;
        if (http.Request.Headers.IfNoneMatch == etag) return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Bytes(json, "application/geo+json");
    });

app.MapAdmin();

// unknown API paths are 404, everything else is the single-page client (/, /admin, …)
app.MapFallback("/api/{**rest}", () => Results.NotFound());
app.MapFallbackToFile("index.html", staticFiles);
app.Run();

static bool TryParseDay(string s, out DateOnly day) =>
    DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

public partial class Program;
