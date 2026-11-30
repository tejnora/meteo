using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Meteo.Api.Aerodromes;

/// <summary>Row of AD 1.3 "Index to aerodromes and heliports" of the Czech eAIP.</summary>
public sealed record AipIndexEntry(string Icao, string Name, string Traffic, string Rules, bool Heliport, bool InAd2);

/// <summary>One runway direction as published (e.g. "06", 060° magnetic, 720 × 23 m).</summary>
public sealed record AipRunway(string Designation, int? MagneticDirection, int? Length, int? Width);

public sealed record AipFrequency(string Name, string Frequency);

/// <summary>Aerodrome details from the VFR Manual page (or AD 2 for aerodromes not in it).</summary>
public sealed record AipDetails(
    string? Status, string? Operation, double Lat, double Lon, double? ElevationM,
    IReadOnlyList<AipFrequency> Frequencies, IReadOnlyList<AipRunway> Runways, string? Wef);

/// <summary>
/// Parsers of the public pages of the Czech AIP (ANS CR, aim.rlp.cz): the eAIP index AD 1.3, the VFR Manual aerodrome
/// pages (lkxx_text_en.html) and the eAIP AD 2 pages. Regex based – the pages are generated with stable ids/markers.
/// </summary>
public static partial class AipParser
{
    // ---- AD 1.3 index ------------------------------------------------------------------------------------

    public static IReadOnlyList<AipIndexEntry> ParseIndex(string html)
    {
        html = SdParams().Replace(html, ""); // hidden data annotations ("TAD_HP;CODE_ICAO;…")
        var result = new List<AipIndexEntry>();
        bool heliports = false;
        foreach (Match row in Row().Matches(html))
        {
            var cells = Cell().Matches(row.Groups[1].Value).Select(c => Text(c.Groups[1].Value)).ToList();
            if (cells.Count == 1)
            {
                if (cells[0].Equals("HELIPORTS", StringComparison.OrdinalIgnoreCase)) heliports = true;
                else if (cells[0].Equals("AERODROMES", StringComparison.OrdinalIgnoreCase)) heliports = false;
                continue;
            }
            if (cells.Count < 7 || !IcaoCode().IsMatch(cells[1])) continue;
            result.Add(new AipIndexEntry(cells[1], cells[0], cells[2], cells[3], heliports, cells[6].StartsWith("AD2", StringComparison.OrdinalIgnoreCase)));
        }
        return result;
    }

    // ---- VFR Manual page -------------------------------------------------------------------------------------

    public static AipDetails? ParseVfrPage(string html)
    {
        var position = Text(Div(html, "aerodrome-poloha"));
        var arp = Arp().Match(position);
        if (!arp.Success) return null;
        double lat = Dms(arp, 1), lon = Dms(arp, 5);

        double? elev = Elev().Match(position) is { Success: true } e ? Number(e.Groups[1].Value) : null;

        var frequencies = FrequencyEntry().Matches(Div(html, "aerodrome-frekvence"))
            .Select(m => new AipFrequency(Text(m.Groups[1].Value), Text(m.Groups[2].Value)))
            .Where(f => f.Frequency.Length > 0).ToList();

        var runways = new List<AipRunway>();
        if (RunwayTable().Match(html) is { Success: true } table)
            foreach (Match row in Row().Matches(table.Groups[1].Value))
            {
                var cells = Cell().Matches(row.Groups[1].Value).Select(c => Text(c.Groups[1].Value)).ToList();
                if (cells.Count < 3 || cells[0].Length == 0 || cells[0] == "RWY") continue;
                var dims = Dimensions().Match(cells[2]);
                runways.Add(new AipRunway(cells[0],
                    Degrees().Match(cells[1]) is { Success: true } d ? int.Parse(d.Groups[1].Value, CultureInfo.InvariantCulture) : null,
                    dims.Success ? (int)Number(dims.Groups[1].Value) : null, dims.Success ? (int)Number(dims.Groups[2].Value) : null));
            }

        var wef = Wef().Match(Text(html)) is { Success: true } w ? w.Groups[1].Value : null;
        return new AipDetails(NullIfEmpty(Text(Div(html, "aerodrome-statut"))), NullIfEmpty(Text(Div(html, "aerodrome-provoz"))),
            lat, lon, elev, frequencies, runways, wef);
    }

    // ---- eAIP AD 2 page (aerodromes missing in the VFR Manual, e.g. military) ----------------------------------

    public static AipDetails? ParseAd2Page(string html)
    {
        var text = Text(html); // the annotations stay in the text and mark the values
        var lat = Ad2Lat().Match(text);
        var lon = Ad2Lon().Match(text);
        if (!lat.Success || !lon.Success) return null;
        double? elev = Ad2ElevM().Match(text) is { Success: true } e ? Number(e.Groups[1].Value) : null;
        return new AipDetails(null, null, Compact(lat.Groups[1].Value, 2, lat.Groups[2].Value), Compact(lon.Groups[1].Value, 3, lon.Groups[2].Value),
            elev, [], [], null);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------

    /// <summary>Inner HTML of the element with the given id (up to the next element with an aerodrome id – good enough here).</summary>
    private static string Div(string html, string id)
    {
        int i = html.IndexOf($"id=\"{id}\"", StringComparison.Ordinal);
        if (i < 0) return "";
        int start = html.IndexOf('>', i) + 1;
        int end = html.IndexOf("id=\"aerodrome-", start, StringComparison.Ordinal);
        if (end >= 0) end = html.LastIndexOf('<', end); // cut before the next element's tag
        return html[start..(end < start ? html.Length : end)];
    }

    internal static string Text(string html)
    {
        var t = Tag().Replace(html, " ");
        t = WebUtility.HtmlDecode(t).Replace(' ', ' ');
        return Whitespace().Replace(t, " ").Trim();
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    private static double Number(string s) => double.Parse(s.Replace(" ", "").Replace(',', '.'), CultureInfo.InvariantCulture);

    private static double Dms(Match m, int g)
    {
        double v = Number(m.Groups[g].Value) + Number(m.Groups[g + 1].Value) / 60 + Number(m.Groups[g + 2].Value) / 3600;
        return m.Groups[g + 3].Value is "S" or "W" ? -v : v;
    }

    /// <summary>"495622.43" (DDMMSS.ss) or "0152254.96" (DDDMMSS.ss) → decimal degrees.</summary>
    private static double Compact(string s, int degDigits, string hemisphere)
    {
        double v = Number(s[..degDigits]) + Number(s[degDigits..(degDigits + 2)]) / 60 + Number(s[(degDigits + 2)..]) / 3600;
        return hemisphere is "S" or "W" ? -v : v;
    }

    [GeneratedRegex("<span class=\"sdParams\"[^>]*>.*?</span>", RegexOptions.Singleline)] private static partial Regex SdParams();
    [GeneratedRegex("<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline)] private static partial Regex Row();
    [GeneratedRegex("<t[dh][^>]*>(.*?)</t[dh]>", RegexOptions.Singleline)] private static partial Regex Cell();
    [GeneratedRegex("^LK[A-Z]{2}$")] private static partial Regex IcaoCode();
    [GeneratedRegex("<[^>]+>")] private static partial Regex Tag();
    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
    [GeneratedRegex("""ARP:\s*(\d+)°\s*(\d+)'\s*(\d+(?:[.,]\d+)?)"\s*([NS]),?\s*(\d+)°\s*(\d+)'\s*(\d+(?:[.,]\d+)?)"\s*([EW])""")] private static partial Regex Arp();
    [GeneratedRegex(@"ELEV:\s*[\d ]+\s*ft\s*/\s*([\d ]+(?:[.,]\d+)?)\s*m")] private static partial Regex Elev();
    [GeneratedRegex("<span>(.*?)</span>(.*?)</div>", RegexOptions.Singleline)] private static partial Regex FrequencyEntry();
    [GeneratedRegex("<table id=\"aerodrome-drahy\"[^>]*>(.*?)</table>", RegexOptions.Singleline)] private static partial Regex RunwayTable();
    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*x\s*(\d+(?:[.,]\d+)?)")] private static partial Regex Dimensions();
    [GeneratedRegex(@"(\d{1,3})\s*°")] private static partial Regex Degrees();
    [GeneratedRegex(@"WEF\s+(\d{1,2} [A-Z]{3} \d{2})")] private static partial Regex Wef();
    [GeneratedRegex(@"(\d{6}(?:\.\d+)?)([NS])\s+TAD_HP;GEO_LAT")] private static partial Regex Ad2Lat();
    [GeneratedRegex(@"(\d{7}(?:\.\d+)?)([EW])\s+TAD_HP;GEO_LONG")] private static partial Regex Ad2Lon();
    [GeneratedRegex(@"/\s*([\d ]+(?:[.,]\d+)?)\s+TAD_HP;VAL_ELEV;\d+\s+m\b")] private static partial Regex Ad2ElevM();
}
