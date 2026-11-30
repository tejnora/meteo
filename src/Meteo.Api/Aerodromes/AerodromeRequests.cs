using System.Text.Encodings.Web;
using System.Text.Json;
using Meteo.Api.Cqrs;
using Meteo.Api.Storage;

namespace Meteo.Api.Aerodromes;

/// <summary>Downloads the aerodromes from the AIP (null = an import is already running, otherwise success).</summary>
public sealed record ImportAerodromesCommand(string Trigger) : ICommand<bool?>;

/// <summary>All aerodromes as GeoJSON (WGS84 points) for the map.</summary>
public sealed record GetAerodromesQuery : IQuery<byte[]>;

internal sealed class AerodromeHandlers(AerodromeImporter importer, MeteoDb db) :
    ICommandHandler<ImportAerodromesCommand, bool?>,
    IQueryHandler<GetAerodromesQuery, byte[]>
{
    private static readonly JsonWriterOptions Writer = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public Task<bool?> HandleAsync(ImportAerodromesCommand c, CancellationToken ct) => importer.ImportAsync(c.Trigger, ct);

    public Task<byte[]> HandleAsync(GetAerodromesQuery q, CancellationToken ct) =>
        Task.FromResult(db.Read(tr => ToGeoJson(tr.GetRelation<IAerodromeTable>().ListById())));

    internal static byte[] ToGeoJson(IEnumerable<AerodromeRow> rows)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Writer))
        {
            w.WriteStartObject();
            w.WriteString("type", "FeatureCollection");
            w.WriteStartArray("features");
            foreach (var a in rows)
            {
                var runways = Pair(JsonSerializer.Deserialize<List<AipRunway>>(a.RunwaysJson) ?? []);
                var main = runways.OrderByDescending(r => r.Length ?? 0).FirstOrDefault();
                w.WriteStartObject();
                w.WriteString("type", "Feature");
                w.WriteStartObject("geometry");
                w.WriteString("type", "Point");
                w.WriteStartArray("coordinates");
                w.WriteNumberValue(Math.Round(a.Lon, 5));
                w.WriteNumberValue(Math.Round(a.Lat, 5));
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteStartObject("properties");
                w.WriteString("icao", a.Icao);
                w.WriteString("name", a.Name);
                w.WriteString("category", a.Category);
                w.WriteString("status", a.Status);
                if (a.ElevationM is { } elev) w.WriteNumber("elevationM", Math.Round(elev));
                // true bearing of the main runway (0–180°) for the symbol; none = round symbol without runway
                if (main?.MagneticDirection is { } dir) w.WriteNumber("heading", Math.Round((dir + AerodromeImporter.MagneticVariation + 360) % 180, 1));
                w.WriteString("runways", string.Join(", ", runways.Select(r => r.Length is { } l ? $"{r.Designation} {l}×{r.Width}" : r.Designation)));
                w.WriteString("frequencies", string.Join(", ",
                    (JsonSerializer.Deserialize<List<AipFrequency>>(a.FrequenciesJson) ?? []).Select(f => $"{f.Name} {f.Frequency}")));
                w.WriteString("url", a.SourceUrl);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    /// <summary>"06" + "24" with the same size → one runway "06/24" (the AIP lists each direction separately).</summary>
    internal static List<AipRunway> Pair(List<AipRunway> directions)
    {
        var result = new List<AipRunway>();
        var left = new List<AipRunway>(directions);
        while (left.Count > 0)
        {
            var a = left[0];
            left.RemoveAt(0);
            int? num = RunwayNumber(a.Designation);
            var b = left.FirstOrDefault(x => x.Length == a.Length && x.Width == a.Width && num is { } n && RunwayNumber(x.Designation) is { } m
                                             && Math.Abs(n - m) == 18 && Suffix(x.Designation) == Opposite(Suffix(a.Designation)));
            if (b is null) { result.Add(a); continue; }
            left.Remove(b);
            var (low, high) = num < RunwayNumber(b.Designation) ? (a, b) : (b, a);
            result.Add(low with { Designation = $"{low.Designation}/{high.Designation}" });
        }
        return result;
    }

    private static int? RunwayNumber(string d) => d.Length >= 2 && int.TryParse(d[..2], out var n) ? n : null;
    private static string Suffix(string d) => d.Length > 2 ? d[2..] : "";
    private static string Opposite(string s) => s switch { "L" => "R", "R" => "L", _ => s };
}

/// <summary>
/// Imports the aerodromes when the database has none, and then whenever the data are older than one AIRAC cycle
/// (28 days). <c>Aerodromes:AutoImport = false</c> switches it off (tests).
/// </summary>
internal sealed class AerodromeImportWorker(AerodromeImporter importer, IServiceScopeFactory scopes, IConfiguration config) : BackgroundService
{
    private static readonly TimeSpan Airac = TimeSpan.FromDays(28);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Aerodromes:AutoImport", true)) return;
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); // let the server start first
        while (!stoppingToken.IsCancellationRequested)
        {
            var state = importer.State;
            if (state.Count == 0 || state.ImportedUtc is null || DateTime.UtcNow - state.ImportedUtc > Airac)
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IDispatcher>()
                    .SendAsync(new ImportAerodromesCommand(state.Count == 0 ? "start (prázdná databáze)" : "plán (nový cyklus AIRAC)"), stoppingToken);
            }
            await Task.Delay(TimeSpan.FromHours(12), stoppingToken);
        }
    }
}
