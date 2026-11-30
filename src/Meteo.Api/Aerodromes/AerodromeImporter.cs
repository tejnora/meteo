using System.Text.Json;
using Meteo.Api.Storage;

namespace Meteo.Api.Aerodromes;

/// <summary>Result / state of the aerodrome import, shown in the administration.</summary>
public sealed record AerodromeImportState(bool Running, int Count, DateTime? ImportedUtc, string? Wef, string? LastError, string? Trigger);

/// <summary>
/// Downloads the aerodromes of the Czech AIP: the index AD 1.3 of the eAIP, then for every aerodrome (heliports are
/// skipped) its VFR Manual page, or the eAIP AD 2 page when the VFR Manual does not contain it (military aerodromes).
/// The result replaces the stored list in one transaction; a failed or incomplete import keeps the previous data.
/// The AIP changes every AIRAC cycle (28 days).
/// </summary>
public sealed class AerodromeImporter(MeteoDb db, IConfiguration config, ILogger<AerodromeImporter> log)
{
    internal const string ImportedKey = "aerodromes.importedUtc";
    internal const string WefKey = "aerodromes.wef";
    internal const string ErrorKey = "aerodromes.lastError";

    /// <summary>Magnetic variation in Czechia: 4.95° E (10/2022) + 9.4′ per year → about 5.6° E in 2026.</summary>
    public const double MagneticVariation = 5.6;

    private static readonly HttpClient Http = CreateClient();
    private readonly SemaphoreSlim _running = new(1, 1);
    private volatile string? _trigger;

    private string IndexUrl => config["Aerodromes:IndexUrl"] ?? "https://aim.rlp.cz/eaip/html/eAIP/LK-AD-1.3-en-GB.html";
    private string VfrUrl(string icao) => (config["Aerodromes:VfrPageUrl"] ?? "https://aim.rlp.cz/vfrmanual/actual/{icao}_text_en.html").Replace("{icao}", icao.ToLowerInvariant());
    private string Ad2Url(string icao) => (config["Aerodromes:Ad2PageUrl"] ?? "https://aim.rlp.cz/eaip/html/eAIP/LK-AD-2.{ICAO}-en-GB.html").Replace("{ICAO}", icao);

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Meteo/1.0");
        return http;
    }

    public bool IsRunning => _running.CurrentCount == 0;

    public AerodromeImportState State => db.Read(tr => new AerodromeImportState(
        IsRunning,
        tr.GetRelation<IAerodromeTable>().ListById().Count(),
        MeteoDb.GetSetting(tr, ImportedKey) is { } t ? DateTime.Parse(t, null, System.Globalization.DateTimeStyles.RoundtripKind) : null,
        MeteoDb.GetSetting(tr, WefKey),
        MeteoDb.GetSetting(tr, ErrorKey) is { Length: > 0 } e ? e : null,
        _trigger));

    /// <summary>Runs the import. Returns null when one is already running, otherwise whether it succeeded.</summary>
    public async Task<bool?> ImportAsync(string trigger, CancellationToken ct)
    {
        if (!await _running.WaitAsync(0, ct)) return null;
        _trigger = trigger;
        try
        {
            var index = AipParser.ParseIndex(await GetPage(IndexUrl, ct) ?? "").Where(e => !e.Heliport).ToList();
            if (index.Count == 0) throw new InvalidDataException("Index letišť AD 1.3 je prázdný – změnil se formát stránky?");

            var rows = new List<AerodromeRow>();
            string? wef = null;
            using var gate = new SemaphoreSlim(2); // be gentle to the AIS server
            var tasks = index.Select(async entry =>
            {
                await gate.WaitAsync(ct);
                try { return (entry, page: await FetchDetails(entry, ct)); }
                finally { gate.Release(); }
            }).ToList();
            foreach (var (entry, page) in await Task.WhenAll(tasks))
            {
                if (page is not { } p) { log.LogWarning("AIP: no position for {Icao} {Name}", entry.Icao, entry.Name); continue; }
                wef ??= p.Details.Wef;
                rows.Add(ToRow(entry, p.Details, p.Url));
            }
            if (rows.Count < index.Count / 2)
                throw new InvalidDataException($"Načteno jen {rows.Count} z {index.Count} letišť – data se neuložila.");

            db.Write(tr =>
            {
                var table = tr.GetRelation<IAerodromeTable>();
                foreach (var old in table.ListById().Select(r => r.Icao).ToList()) table.RemoveById(old);
                foreach (var row in rows) table.Insert(row);
                MeteoDb.SetSetting(tr, ImportedKey, DateTime.UtcNow.ToString("O"));
                MeteoDb.SetSetting(tr, WefKey, wef ?? "");
                MeteoDb.SetSetting(tr, ErrorKey, "");
            });
            log.LogInformation("AIP: imported {Count} aerodromes (WEF {Wef}, {Trigger})", rows.Count, wef, trigger);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogError(ex, "AIP aerodrome import failed");
            db.Write(tr => MeteoDb.SetSetting(tr, ErrorKey, ex.Message));
            return false;
        }
        finally
        {
            _trigger = null;
            _running.Release();
        }
    }

    private async Task<(AipDetails Details, string Url)?> FetchDetails(AipIndexEntry entry, CancellationToken ct)
    {
        try
        {
            var vfr = VfrUrl(entry.Icao);
            if (await GetPage(vfr, ct) is { } v && AipParser.ParseVfrPage(v) is { } d) return (d, vfr);
            var ad2 = Ad2Url(entry.Icao);
            if (await GetPage(ad2, ct) is { } a && AipParser.ParseAd2Page(a) is { } d2) return (d2, ad2);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "AIP: {Icao} not loaded", entry.Icao); // one aerodrome less; the import goes on
        }
        return null;
    }

    /// <summary>The page, or null for 404; transient network errors (the AIS server sometimes drops connections) are retried.</summary>
    private static async Task<string?> GetPage(string url, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var r = await Http.GetAsync(url, ct);
                if (r.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
                r.EnsureSuccessStatusCode();
                return await r.Content.ReadAsStringAsync(ct);
            }
            catch (Exception ex) when (attempt < 3 && (ex is HttpRequestException or IOException || ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
            }
        }
    }

    internal static AerodromeRow ToRow(AipIndexEntry e, AipDetails d, string url) => new()
    {
        Icao = e.Icao, Name = e.Name, Category = Category(e, d), Status = d.Status, Traffic = e.Traffic, Rules = e.Rules,
        Lat = d.Lat, Lon = d.Lon, ElevationM = d.ElevationM, SourceUrl = url,
        RunwaysJson = JsonSerializer.Serialize(d.Runways), FrequenciesJson = JsonSerializer.Serialize(d.Frequencies),
    };

    /// <summary>mil = military, intl = main aerodromes with an AD 2 section, public = public domestic, private = non-public.</summary>
    internal static string Category(AipIndexEntry e, AipDetails d) =>
        e.Traffic.Contains("MIL", StringComparison.OrdinalIgnoreCase) ? "mil"
        : e.InAd2 ? "intl"
        : d.Status?.StartsWith("Public", StringComparison.OrdinalIgnoreCase) == true ? "public"
        : "private";
}
