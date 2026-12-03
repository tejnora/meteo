using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meteo.Api.Admin;
using Meteo.Api.Storage;

namespace Meteo.Api.Turnpoints;

/// <summary>A turn point for flight preparation (WGS 84); elevation in m AMSL when the file gives it.</summary>
public sealed record Turnpoint(string Name, string? Code, double Lat, double Lon, double? ElevationM);

/// <summary>State of the turn point file for the administration.</summary>
public sealed record TurnpointState(
    string? FileName, DateTime? UploadedUtc, string? UploadedBy, IReadOnlyList<Turnpoint> Points, IReadOnlyList<string> Warnings);

/// <summary>
/// Turn points from a SeeYou .cup file uploaded in the administration. The file is kept in the database settings;
/// the map gets the points as GeoJSON.
/// </summary>
public sealed partial class TurnpointService(MeteoDb db)
{
    public const int MaxFileBytes = 2 * 1024 * 1024, MaxPoints = 2000;
    private const string TextKey = "turnpoints.text", MetaKey = "turnpoints.meta";

    private sealed record Meta(string FileName, DateTime UploadedUtc, string UploadedBy);
    private sealed record Snapshot(Meta? Meta, CupResult Parsed, byte[] GeoJson, string ETag);
    public sealed record CupResult(List<Turnpoint> Points, List<string> Warnings);

    private static readonly JsonWriterOptions Writer = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Lock _lock = new();
    private Snapshot? _snapshot;

    static TurnpointService() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public TurnpointState State
    {
        get
        {
            var s = Current;
            return new TurnpointState(s.Meta?.FileName, s.Meta?.UploadedUtc, s.Meta?.UploadedBy, s.Parsed.Points, s.Parsed.Warnings.Take(20).ToList());
        }
    }

    public (byte[] Json, string ETag) GeoJson { get { var s = Current; return (s.GeoJson, s.ETag); } }

    /// <summary>Stores a new .cup file (UTF-8, otherwise Windows-1250). Fails if there is no turn point in it.</summary>
    public TurnpointState Upload(string fileName, byte[] content, string user)
    {
        if (content.Length == 0) throw new AdminException("Soubor je prázdný.");
        if (content.Length > MaxFileBytes) throw new AdminException($"Soubor je větší než {MaxFileBytes / 1024 / 1024} MB.");
        var text = Decode(content);
        var parsed = Parse(text);
        if (parsed.Points.Count == 0)
            throw new AdminException("V souboru nejsou žádné body ve formátu SeeYou .cup." +
                                     (parsed.Warnings.Count > 0 ? " " + string.Join("; ", parsed.Warnings.Take(3)) : ""));
        if (parsed.Points.Count > MaxPoints) throw new AdminException($"Soubor má víc než {MaxPoints} bodů.");
        var meta = new Meta(Path.GetFileName(fileName.Trim()) is { Length: > 0 } n ? n : "otočné body.cup", DateTime.UtcNow, user);
        db.Write(tr =>
        {
            MeteoDb.SetSetting(tr, TextKey, text);
            MeteoDb.SetSetting(tr, MetaKey, JsonSerializer.Serialize(meta));
        });
        Invalidate();
        return State;
    }

    public void Delete()
    {
        db.Write(tr =>
        {
            tr.GetRelation<ISettingTable>().RemoveById(TextKey);
            tr.GetRelation<ISettingTable>().RemoveById(MetaKey);
        });
        Invalidate();
    }

    private static string Decode(byte[] content)
    {
        try { return new UTF8Encoding(false, true).GetString(content).TrimStart('﻿'); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(1250).GetString(content); }
    }

    // ---- SeeYou .cup ------------------------------------------------------------------------------------

    /// <summary>
    /// Reads the waypoints of a .cup file: comma separated, "quoted" texts, columns
    /// name, code, country, lat (DDMM.mmmN), lon (DDDMM.mmmE), elev (m or ft), …; the header line and the task
    /// section ("-----Related Tasks-----") are skipped. Unreadable lines are reported and left out.
    /// </summary>
    public static CupResult Parse(string text)
    {
        var points = new List<Turnpoint>();
        var warnings = new List<string>();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (int n = 0; n < lines.Length; n++)
        {
            var line = lines[n].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("-----Related Tasks", StringComparison.OrdinalIgnoreCase)) break;
            var f = SplitCsv(line);
            var name = Unquote(f[0]);
            if (n == 0 && name.Equals("name", StringComparison.OrdinalIgnoreCase)) continue; // header
            if (f.Length < 5) { warnings.Add($"řádek {n + 1}: málo sloupců"); continue; }
            double? lat = CupCoordinate(f[3], true), lon = CupCoordinate(f[4], false);
            if (name.Length == 0) { warnings.Add($"řádek {n + 1}: chybí název"); continue; }
            if (lat is not { } la || lon is not { } lo) { warnings.Add($"řádek {n + 1} ({name}): nečitelné souřadnice"); continue; }
            var code = Unquote(f[1]);
            points.Add(new Turnpoint(name, code.Length > 0 ? code : null, Math.Round(la, 6), Math.Round(lo, 6), f.Length > 5 ? Elevation(f[5]) : null));
        }
        return new CupResult(points, warnings);
    }

    private static string Unquote(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"') s = s[1..^1].Replace("\"\"", "\"");
        return s.Trim();
    }

    private static string[] SplitCsv(string line)
    {
        var res = new List<string>();
        var cur = new StringBuilder();
        bool quoted = false;
        foreach (char c in line)
        {
            if (c == '"') { quoted = !quoted; cur.Append(c); }
            else if (c == ',' && !quoted) { res.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(c);
        }
        res.Add(cur.ToString());
        return res.ToArray();
    }

    [GeneratedRegex(@"^(\d{2,3})(\d{2}(?:\.\d+)?)([NSEW])$", RegexOptions.IgnoreCase)]
    private static partial Regex CupRegex();

    [GeneratedRegex(@"^(-?\d+(?:\.\d+)?)\s*(m|ft)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ElevationRegex();

    /// <summary>DDMM.mmmN (latitude) or DDDMM.mmmE (longitude) in degrees; null when it is not one.</summary>
    internal static double? CupCoordinate(string text, bool latitude)
    {
        var m = CupRegex().Match(Unquote(text));
        if (!m.Success) return null;
        char hemi = char.ToUpperInvariant(m.Groups[3].Value[0]);
        if ((hemi is 'N' or 'S') != latitude || m.Groups[1].Value.Length != (latitude ? 2 : 3)) return null;
        double minutes = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        if (minutes >= 60) return null;
        double v = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + minutes / 60;
        if (v > (latitude ? 90 : 180)) return null;
        return hemi is 'S' or 'W' ? -v : v;
    }

    private static double? Elevation(string text)
    {
        var m = ElevationRegex().Match(Unquote(text));
        if (!m.Success) return null;
        double v = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return Math.Round(m.Groups[2].Value.Equals("ft", StringComparison.OrdinalIgnoreCase) ? v * 0.3048 : v);
    }

    // ---- snapshot --------------------------------------------------------------------------------------

    private void Invalidate() { lock (_lock) _snapshot = null; }

    private Snapshot Current { get { lock (_lock) return _snapshot ??= Load(); } }

    private Snapshot Load()
    {
        var (text, metaJson) = db.Read(tr => (MeteoDb.GetSetting(tr, TextKey), MeteoDb.GetSetting(tr, MetaKey)));
        Meta? meta = null;
        try { meta = metaJson is null ? null : JsonSerializer.Deserialize<Meta>(metaJson); } catch (JsonException) { /* older form */ }
        var parsed = text is null || meta is null ? new CupResult([], []) : Parse(text);
        return new Snapshot(meta, parsed, ToGeoJson(parsed.Points), $"\"tp-{meta?.UploadedUtc.Ticks ?? 0}\"");
    }

    internal static byte[] ToGeoJson(IEnumerable<Turnpoint> points)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Writer))
        {
            w.WriteStartObject();
            w.WriteString("type", "FeatureCollection");
            w.WriteStartArray("features");
            int i = 0;
            foreach (var p in points)
            {
                w.WriteStartObject();
                w.WriteString("type", "Feature");
                w.WriteStartObject("geometry");
                w.WriteString("type", "Point");
                w.WriteStartArray("coordinates");
                w.WriteNumberValue(p.Lon);
                w.WriteNumberValue(p.Lat);
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteStartObject("properties");
                w.WriteNumber("id", i++);
                w.WriteString("name", p.Name);
                if (p.Code is not null) w.WriteString("code", p.Code);
                if (p.ElevationM is { } e) w.WriteNumber("elevationM", e);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return ms.ToArray();
    }
}
