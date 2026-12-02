using System.Globalization;
using System.Text.RegularExpressions;

namespace Meteo.Api.Airspaces;

/// <summary>Vertical limit of an airspace as written in the file, with an approximate height for filtering.</summary>
/// <param name="Meters">Approximate height (m): MSL as is, flight levels in the standard atmosphere, AGL above the ground
/// taken as above sea level (conservative – the airspace is never hidden too early); +∞ for UNL.</param>
public sealed record AirspaceLimit(string Text, double Meters);

/// <summary>One airspace of an OpenAir file. Points are (lat, lon) in degrees, the ring is closed.</summary>
public sealed record Airspace(
    string Name, string Class, string? Type, string Category, AirspaceLimit Lower, AirspaceLimit Upper,
    string? Frequency, string? Station, string Color, IReadOnlyList<(double Lat, double Lon)> Ring);

public sealed record OpenAirResult(IReadOnlyList<Airspace> Airspaces, IReadOnlyList<string> Warnings, string? Effective);

/// <summary>
/// Parser of the OpenAir airspace format (e.g. the CZ files of Aeroklub ČR): AC class, AN name, AH/AL limits, AF/AG
/// frequency and station, AY type, SP pen colour, DP points, V X= centre / V D= direction, DA and DB arcs, DC circles.
/// A record with a class and a pen but no name and no geometry sets the colour of that class (or type) for the records after it.
/// </summary>
public static partial class OpenAirParser
{
    private const double FeetToMeters = 0.3048;
    private const double NmToMeters = 1852;
    private const double EarthRadius = 6371000;
    /// <summary>Angular step of generated arcs and circles (degrees).</summary>
    private const double ArcStep = 3;

    public static OpenAirResult Parse(string text)
    {
        var result = new List<Airspace>();
        var warnings = new List<string>();
        var styles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? effective = null;
        Record? cur = null;
        int lineNo = 0;

        void Finish()
        {
            if (cur is null) return;
            var r = cur;
            cur = null;
            if (r.Name is null && r.Points.Count == 0)
            {
                // class style: "AC Q / SP 0,2,127,0,127"
                if (r.Class is not null && r.Pen is not null) styles[r.Class] = r.Pen;
                return;
            }
            if (r.Points.Count < 3)
            {
                warnings.Add($"řádek {r.Line}: prostor {r.Name ?? "(bez jména)"} nemá tvar – přeskočen");
                return;
            }
            if (r.Points[0] != r.Points[^1]) r.Points.Add(r.Points[0]);
            var cls = r.Class ?? "?";
            var color = r.Pen
                        ?? (r.Type is not null && styles.TryGetValue(r.Type, out var byType) ? byType : null)
                        ?? (styles.TryGetValue(cls, out var byClass) ? byClass : null)
                        ?? DefaultColor(cls);
            result.Add(new Airspace(
                r.Name ?? "(bez jména)", cls, r.Type, Categorize(cls, r.Type, r.Name),
                r.Lower ?? new AirspaceLimit("GND", 0), r.Upper ?? new AirspaceLimit("UNL", double.PositiveInfinity),
                r.Frequency, r.Station, color, r.Points));
        }

        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line[0] == '*')
            {
                if (effective is null && EffectiveRx().Match(line) is { Success: true } em) effective = em.Groups[1].Value;
                continue;
            }
            int star = line.IndexOf('*');
            if (star > 0) line = line[..star].TrimEnd();
            int sp = line.IndexOf(' ');
            var cmd = (sp < 0 ? line : line[..sp]).ToUpperInvariant();
            var arg = sp < 0 ? "" : line[(sp + 1)..].Trim();

            try
            {
                if (cmd == "AC")
                {
                    Finish();
                    cur = new Record { Class = arg.ToUpperInvariant(), Line = lineNo };
                    continue;
                }
                if (cur is null)
                {
                    if (cmd is "AN" or "DP" or "DC" or "DA" or "DB") warnings.Add($"řádek {lineNo}: {cmd} před AC – ignorováno");
                    continue;
                }
                switch (cmd)
                {
                    case "AN": cur.Name = arg; break;
                    case "AY": cur.Type = arg.ToUpperInvariant(); break;
                    case "AF": cur.Frequency = arg; break;
                    case "AG": cur.Station = arg; break;
                    case "AH": cur.Upper = ParseLimit(arg); break;
                    case "AL": cur.Lower = ParseLimit(arg); break;
                    case "SP": cur.Pen = ParsePen(arg) ?? cur.Pen; break;
                    case "DP": cur.Points.Add(ParseCoord(arg)); break;
                    case "V": ParseVariable(cur, arg); break;
                    case "DC":
                        cur.Points.AddRange(Circle(Center(cur), ParseNumber(arg) * NmToMeters));
                        break;
                    case "DA":
                    {
                        var p = arg.Split(',').Select(s => ParseNumber(s)).ToArray();
                        if (p.Length != 3) throw new FormatException("DA potřebuje poloměr, počáteční a koncový úhel");
                        cur.Points.AddRange(Arc(Center(cur), p[0] * NmToMeters, p[0] * NmToMeters, p[1], p[2], cur.Clockwise));
                        break;
                    }
                    case "DB":
                    {
                        var parts = arg.Split(',');
                        if (parts.Length != 2) throw new FormatException("DB potřebuje dva body");
                        var c = Center(cur);
                        var a = ParseCoord(parts[0]);
                        var b = ParseCoord(parts[1]);
                        var (ra, ba) = Polar(c, a);
                        var (rb, bb) = Polar(c, b);
                        cur.Points.Add(a);
                        cur.Points.AddRange(Arc(c, ra, rb, ba, bb, cur.Clockwise).Skip(1).SkipLast(1));
                        cur.Points.Add(b);
                        break;
                    }
                    // SB (brush), AT (label position) and others do not matter here
                }
            }
            catch (FormatException e)
            {
                warnings.Add($"řádek {lineNo}: {e.Message} ({raw.Trim()})");
            }
        }
        Finish();
        return new OpenAirResult(result, warnings, effective);
    }

    private sealed class Record
    {
        public string? Class, Name, Type, Frequency, Station, Pen;
        public AirspaceLimit? Lower, Upper;
        public (double Lat, double Lon)? Center;
        public bool Clockwise = true;
        public readonly List<(double Lat, double Lon)> Points = new();
        public int Line;
    }

    private static (double Lat, double Lon) Center(Record r) => r.Center ?? throw new FormatException("oblouk nebo kruh bez středu (V X=)");

    private static void ParseVariable(Record r, string arg)
    {
        int eq = arg.IndexOf('=');
        if (eq < 0) throw new FormatException("V bez =");
        var name = arg[..eq].Trim().ToUpperInvariant();
        var value = arg[(eq + 1)..].Trim();
        if (name == "X") r.Center = ParseCoord(value);
        else if (name == "D") r.Clockwise = !value.StartsWith('-');
    }

    // ---- values ----------------------------------------------------------------------------------------------

    /// <summary>"FL 95", "FL95", "4000 MSL", "4000ft AMSL", "0 AGL", "GND", "SFC", "UNL"; feet unless "m" is given.</summary>
    internal static AirspaceLimit ParseLimit(string s)
    {
        var t = s.Trim().ToUpperInvariant();
        if (t is "GND" or "SFC" or "0") return new AirspaceLimit("GND", 0);
        if (t.StartsWith("UNL")) return new AirspaceLimit("UNL", double.PositiveInfinity);
        var fl = FlightLevelRx().Match(t);
        if (fl.Success)
        {
            var level = double.Parse(fl.Groups[1].Value, CultureInfo.InvariantCulture);
            return new AirspaceLimit($"FL {level:0}", level * 100 * FeetToMeters);
        }
        var m = HeightRx().Match(t);
        if (!m.Success) throw new FormatException($"neznámá výška \"{s.Trim()}\"");
        var value = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        bool meters = m.Groups[2].Value == "M";
        bool agl = t.Contains("AGL") || t.Contains("GND") || t.Contains("SFC");
        double heightM = meters ? value : value * FeetToMeters;
        if (value == 0 && agl) return new AirspaceLimit("GND", 0);
        return new AirspaceLimit($"{value:0}{(meters ? " m" : " ft")} {(agl ? "AGL" : "MSL")}", heightM);
    }

    /// <summary>"0,2,127,0,127" (style, width, r, g, b) → "#7F007F"; null for an invisible pen.</summary>
    private static string? ParsePen(string s)
    {
        var p = s.Split(',').Select(x => int.TryParse(x.Trim(), out var v) ? v : -1).ToArray();
        if (p.Length < 5 || p[2] < 0 || p[3] < 0 || p[4] < 0) return null;
        return $"#{Math.Min(255, p[2]):X2}{Math.Min(255, p[3]):X2}{Math.Min(255, p[4]):X2}";
    }

    private static double ParseNumber(string s)
    {
        var m = NumberRx().Match(s);
        if (!m.Success) throw new FormatException($"chybí číslo v \"{s.Trim()}\"");
        return double.Parse(m.Value, CultureInfo.InvariantCulture);
    }

    /// <summary>"50:06:11 N 015:14:37 E", "50:06.5N 15:14.2E", "50:06:11.5 N, 015:14:37.2 E".</summary>
    internal static (double Lat, double Lon) ParseCoord(string s)
    {
        var m = CoordRx().Match(s);
        if (!m.Success) throw new FormatException($"neznámá souřadnice \"{s.Trim()}\"");
        static double Dms(string v)
        {
            var parts = v.Split(':').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            return parts[0] + (parts.Length > 1 ? parts[1] / 60 : 0) + (parts.Length > 2 ? parts[2] / 3600 : 0);
        }
        double lat = Dms(m.Groups[1].Value) * (m.Groups[2].Value.Equals("S", StringComparison.OrdinalIgnoreCase) ? -1 : 1);
        double lon = Dms(m.Groups[3].Value) * (m.Groups[4].Value.Equals("W", StringComparison.OrdinalIgnoreCase) ? -1 : 1);
        return (lat, lon);
    }

    // ---- geometry (local plane around the centre; arcs are at most tens of km) ----------------------------------

    /// <summary>Distance (m) and bearing (degrees clockwise from north) of a point from the centre.</summary>
    private static (double R, double Bearing) Polar((double Lat, double Lon) c, (double Lat, double Lon) p)
    {
        double x = (p.Lon - c.Lon) * Math.PI / 180 * EarthRadius * Math.Cos(c.Lat * Math.PI / 180);
        double y = (p.Lat - c.Lat) * Math.PI / 180 * EarthRadius;
        return (Math.Sqrt(x * x + y * y), (Math.Atan2(x, y) * 180 / Math.PI + 360) % 360);
    }

    private static (double Lat, double Lon) FromPolar((double Lat, double Lon) c, double r, double bearing)
    {
        double b = bearing * Math.PI / 180;
        double x = r * Math.Sin(b), y = r * Math.Cos(b);
        return (c.Lat + y / EarthRadius * 180 / Math.PI, c.Lon + x / (EarthRadius * Math.Cos(c.Lat * Math.PI / 180)) * 180 / Math.PI);
    }

    /// <summary>Arc from bearing <paramref name="from"/> to <paramref name="to"/> (both ends included), the radius changing linearly.</summary>
    private static IEnumerable<(double Lat, double Lon)> Arc((double Lat, double Lon) c, double r0, double r1, double from, double to, bool clockwise)
    {
        double sweep = clockwise ? Mod360(to - from) : -Mod360(from - to);
        if (Math.Abs(sweep) < 1e-9) sweep = clockwise ? 360 : -360; // same start and end angle = full circle
        int n = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / ArcStep));
        for (int i = 0; i <= n; i++)
        {
            double t = (double)i / n;
            yield return FromPolar(c, r0 + (r1 - r0) * t, from + sweep * t);
        }
    }

    private static IEnumerable<(double Lat, double Lon)> Circle((double Lat, double Lon) c, double r) => Arc(c, r, r, 0, 360, true);

    private static double Mod360(double a) => (a % 360 + 360) % 360;

    // ---- categories ----------------------------------------------------------------------------------------------

    /// <summary>Human readable kind of airspace for the map readout.</summary>
    private static string Categorize(string cls, string? type, string? name)
    {
        var n = (name ?? "").ToUpperInvariant();
        if (type == "CTR" || n.StartsWith("CTR") || n.StartsWith("MCTR")) return "CTR";
        if (n.StartsWith("TMA") || n.StartsWith("MTMA")) return "TMA";
        if (n.StartsWith("DROPZONE")) return "výsadky";
        if (n.StartsWith("PGZ")) return "paragliding";
        if (n.StartsWith("ATZ")) return "ATZ";
        if (n.Contains("RMZ")) return "RMZ";
        if (n.Contains("TSA")) return "TSA";
        if (n.Contains("TRA")) return cls == "GS" ? "TRA (plachtaři)" : "TRA";
        if (n.StartsWith("NTM")) return "národní park";
        return cls switch
        {
            "P" => "zakázaný (P)",
            "R" => "omezený (R)",
            "Q" => "nebezpečný (D)",
            "GS" => "plachtařský sektor",
            "W" => "vlny",
            _ => $"třída {cls}",
        };
    }

    private static string DefaultColor(string cls) => cls switch
    {
        "C" or "CTR" => "#E00000",
        "D" => "#0000FF",
        "E" => "#008000",
        "P" => "#B00000",
        "R" => "#E06000",
        "Q" => "#7F007F",
        "GS" or "W" => "#FF64FF",
        _ => "#404040",
    };

    [GeneratedRegex(@"EFFECTIVE\s+(\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex EffectiveRx();
    [GeneratedRegex(@"^FL\s*(\d+(?:\.\d+)?)")]
    private static partial Regex FlightLevelRx();
    [GeneratedRegex(@"^(\d+(?:\.\d+)?)\s*(FT|F|M)?(?![A-Z])")]
    private static partial Regex HeightRx();
    [GeneratedRegex(@"-?\d+(?:\.\d+)?")]
    private static partial Regex NumberRx();
    [GeneratedRegex(@"(\d+(?::\d+(?:\.\d+)?){0,2})\s*([NS])\s*,?\s*(\d+(?::\d+(?:\.\d+)?){0,2})\s*([EW])", RegexOptions.IgnoreCase)]
    private static partial Regex CoordRx();
}
