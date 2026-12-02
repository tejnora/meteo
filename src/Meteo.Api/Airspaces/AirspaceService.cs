using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Meteo.Api.Admin;
using Meteo.Api.Storage;

namespace Meteo.Api.Airspaces;

/// <summary>State of the airspace file for the administration.</summary>
public sealed record AirspaceState(
    string? FileName, DateTime? UploadedUtc, string? UploadedBy, string? Effective, int Count, int Shown, double? MaxHeightM,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Airspaces from an OpenAir text file uploaded in the administration. The file and the height limit are kept in the
/// database (settings); the map gets GeoJSON outlines of the airspaces whose lower limit lies below the limit.
/// </summary>
public sealed class AirspaceService(MeteoDb db)
{
    public const int MaxFileBytes = 5 * 1024 * 1024;
    private const string TextKey = "airspace.text", MetaKey = "airspace.meta", MaxHeightKey = "airspace.maxHeightM";

    private sealed record Meta(string FileName, DateTime UploadedUtc, string UploadedBy);
    private sealed record Snapshot(Meta? Meta, double? MaxHeightM, OpenAirResult Parsed, byte[] GeoJson, string ETag);

    private static readonly JsonWriterOptions Writer = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Lock _lock = new();
    private Snapshot? _snapshot;

    static AirspaceService() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public AirspaceState State
    {
        get
        {
            var s = Current;
            return new AirspaceState(s.Meta?.FileName, s.Meta?.UploadedUtc, s.Meta?.UploadedBy, s.Parsed.Effective,
                s.Parsed.Airspaces.Count, s.Parsed.Airspaces.Count(a => Visible(a, s.MaxHeightM)), s.MaxHeightM,
                s.Parsed.Warnings.Take(20).ToList());
        }
    }

    /// <summary>GeoJSON of the airspaces shown on the map and its ETag (changes with the file and the limit).</summary>
    public (byte[] Json, string ETag) GeoJson { get { var s = Current; return (s.GeoJson, s.ETag); } }

    /// <summary>Stores a new file (bytes as uploaded: UTF-8, otherwise Windows-1250). Fails if nothing usable is in it.</summary>
    public AirspaceState Upload(string fileName, byte[] content, string user)
    {
        if (content.Length == 0) throw new AdminException("Soubor je prázdný.");
        if (content.Length > MaxFileBytes) throw new AdminException($"Soubor je větší než {MaxFileBytes / 1024 / 1024} MB.");
        var text = Decode(content);
        var parsed = OpenAirParser.Parse(text);
        if (parsed.Airspaces.Count == 0)
            throw new AdminException("V souboru nejsou žádné vzdušné prostory ve formátu OpenAir." +
                                     (parsed.Warnings.Count > 0 ? " " + string.Join("; ", parsed.Warnings.Take(3)) : ""));
        var meta = new Meta(Path.GetFileName(fileName.Trim()) is { Length: > 0 } n ? n : "vzdušné prostory.txt", DateTime.UtcNow, user);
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

    /// <summary>Airspaces whose lower limit is at or above this height (m AMSL) are not shown; null = all.</summary>
    public void SetMaxHeight(double? meters)
    {
        if (meters is { } m && (!double.IsFinite(m) || m <= 0 || m > 20000)) throw new AdminException("Výška musí být mezi 1 a 20 000 m.");
        db.Write(tr =>
        {
            if (meters is { } v) MeteoDb.SetSetting(tr, MaxHeightKey, v.ToString(System.Globalization.CultureInfo.InvariantCulture));
            else tr.GetRelation<ISettingTable>().RemoveById(MaxHeightKey);
        });
        Invalidate();
    }

    private static bool Visible(Airspace a, double? maxHeightM) => maxHeightM is not { } max || a.Lower.Meters < max;

    private static string Decode(byte[] content)
    {
        try { return new UTF8Encoding(false, true).GetString(content).TrimStart('﻿'); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(1250).GetString(content); }
    }

    private void Invalidate() { lock (_lock) _snapshot = null; }

    private Snapshot Current
    {
        get
        {
            lock (_lock) return _snapshot ??= Load();
        }
    }

    private Snapshot Load()
    {
        var (text, metaJson, maxText) = db.Read(tr => (MeteoDb.GetSetting(tr, TextKey), MeteoDb.GetSetting(tr, MetaKey), MeteoDb.GetSetting(tr, MaxHeightKey)));
        var meta = metaJson is null ? null : JsonSerializer.Deserialize<Meta>(metaJson);
        double? max = double.TryParse(maxText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m) ? m : null;
        var parsed = text is null ? new OpenAirResult([], [], null) : OpenAirParser.Parse(text);
        var json = ToGeoJson(parsed.Airspaces.Where(a => Visible(a, max)));
        var etag = $"\"{meta?.UploadedUtc.Ticks ?? 0}-{max ?? 0}\"";
        return new Snapshot(meta, max, parsed, json, etag);
    }

    internal static byte[] ToGeoJson(IEnumerable<Airspace> airspaces)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Writer))
        {
            w.WriteStartObject();
            w.WriteString("type", "FeatureCollection");
            w.WriteStartArray("features");
            // the highest first, so lower (more relevant) airspaces are drawn over them
            foreach (var a in airspaces.OrderByDescending(a => a.Lower.Meters))
            {
                w.WriteStartObject();
                w.WriteString("type", "Feature");
                w.WriteStartObject("geometry");
                w.WriteString("type", "Polygon");
                w.WriteStartArray("coordinates");
                w.WriteStartArray();
                foreach (var (lat, lon) in a.Ring)
                {
                    w.WriteStartArray();
                    w.WriteNumberValue(Math.Round(lon, 5));
                    w.WriteNumberValue(Math.Round(lat, 5));
                    w.WriteEndArray();
                }
                w.WriteEndArray();
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteStartObject("properties");
                w.WriteString("name", a.Name);
                w.WriteString("category", a.Category);
                w.WriteString("color", a.Color);
                w.WriteString("lower", a.Lower.Text);
                w.WriteString("upper", a.Upper.Text);
                if (a.Frequency is not null) w.WriteString("frequency", a.Frequency);
                if (a.Station is not null) w.WriteString("station", a.Station);
                // dashed: airspaces that are active only sometimes (TRA/TSA, sectors, drop zones, paragliding)
                w.WriteBoolean("dashed", a.Category is "TRA" or "TSA" or "TRA (plachtaři)" or "plachtařský sektor" or "výsadky" or "paragliding");
                w.WriteBoolean("prohibited", a.Class == "P");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return ms.ToArray();
    }
}
