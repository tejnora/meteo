using Meteo.Core.Geo;

namespace Meteo.Core.Model;

/// <summary>Names of the gridded fields stored for each forecast hour.</summary>
public static class FieldNames
{
    public const string CloudLow = "clcl";     // %
    public const string CloudMid = "clcm";     // %
    public const string CloudHigh = "clch";    // %
    /// <summary>m AMSL, base of the lowest cloud layer covering more than half of the sky (model CEILING, ≥ 5/8); NaN = none.</summary>
    public const string Ceiling = "ceiling";
    public const string Precip = "prec";       // mm/h (previous hour)
    public const string ShowerPrecip = "shower"; // mm/h where weather is convective (showers / thunder)
    public const string Thunder = "thunder";   // 0..1 fraction of sub-samples with thunderstorm
    public const string WindU10 = "u10";       // m/s, map (UTM grid) oriented
    public const string WindV10 = "v10";
    public const string Temperature2m = "t2m"; // °C
    public const string Dewpoint2m = "td2";    // °C
    public const string RadDirect = "swdir";   // W/m², direct shortwave on horizontal surface, mean of previous hour
    public const string RadDiffuse = "swdif";  // W/m², diffuse shortwave, mean of previous hour
    public const string SensibleHeat = "shf";  // W/m², upward positive, mean of previous hour
    public const string MixingHeight = "mh";   // m above ground
    public const string Cape = "cape";         // J/kg (mixed layer)
    public const string DryConvTop = "htopdc"; // m AMSL, top of dry convection (NaN = none)
    public const string CuBase = "cubase";     // m AMSL, base of shallow convective cloud (NaN = none)
    public const string CuFraction = "cufrac"; // 0..1 share of the cell with convective cloud base
    public const string ModelTerrain = "hsurf"; // m AMSL, model orography
    /// <summary>Soil moisture index of the top 9 cm: 0 = wilting point, 1 = field capacity (wetter up to the pore volume). NaN = rock, water, town.</summary>
    public const string SoilMoisture = "smi";
    /// <summary>Precipitation (mm) of the last 24 / 48 h before the valid time: past hours from the history of short-range runs, the rest from the run.</summary>
    public const string Precip24h = "prec24";
    public const string Precip48h = "prec48";
    /// <summary>[hours missing in the 24 h sum, hours missing in the 48 h sum] – past hours for which no model run was available.</summary>
    public const string PrecipPastMissing = "precmiss";

    /// <summary>Wind component at a height above mean sea level, map oriented (m/s). NaN below terrain.</summary>
    public static string WindU(int heightAmsl) => $"u{heightAmsl}m";
    public static string WindV(int heightAmsl) => $"v{heightAmsl}m";

    /// <summary>
    /// The same field in full model resolution on <see cref="ForecastRun.DetailWindow"/> (ICON-D2 hours only):
    /// used by the thermal model instead of the 5 km field.
    /// </summary>
    public static string Detail(string name) => "hr." + name;

    /// <summary>Fields kept in full ICON-D2 resolution for the thermal model.</summary>
    public static readonly string[] DetailFields =
    [
        ModelTerrain, Temperature2m, Dewpoint2m, MixingHeight, DryConvTop, CuBase, CuFraction, Cape, CloudLow,
        ShowerPrecip, Thunder, SensibleHeat, RadDirect, RadDiffuse,
    ];
}

public sealed class ForecastOptions
{
    public GridDefinition Grid { get; init; } = GridDefinition.CzechRepublic5Km;
    /// <summary>Heights (m AMSL) at which wind is interpolated.</summary>
    public IReadOnlyList<int> WindHeights { get; init; } = new[] { 500, 1000, 1500, 2000, 2500, 3000 };
    /// <summary>First and last local hour of the soaring day (inclusive).</summary>
    public int DayStartHour { get; init; } = 8;
    public int DayEndHour { get; init; } = 19;
    /// <summary>Number of days (days 4–5 come from ICON-EU in 3-hour steps).</summary>
    public int Days { get; init; } = 5;
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague");
    public int MaxParallelDownloads { get; init; } = 8;
    /// <summary>
    /// Minimum mean vertical spacing (m) between model levels used for wind interpolation.
    /// 0 = use all adjacent levels (most accurate, roughly twice the download volume).
    /// </summary>
    public double MinLevelSpacing { get; init; } = 250;
    /// <summary>ICON-D2 source; null = use ICON-EU only (e.g. for archive replays, ICON-D2 is not archived).</summary>
    public Dwd.IconModel? IconD2 { get; init; } = Dwd.IconModel.IconD2;
    public Dwd.IconModel IconEu { get; init; } = Dwd.IconModel.IconEu;
    /// <summary>Use these runs instead of searching the latest published ones (archive replays).</summary>
    public DateTime? IconD2Run { get; init; }
    public DateTime? IconEuRun { get; init; }
    /// <summary>
    /// Keep the thermal-relevant ICON-D2 fields in full model resolution (0.02°) next to the 5 km fields, so that thermals
    /// are computed from them directly (about 3.4 MB more per ICON-D2 hour). False = everything from the 5 km grid.
    /// </summary>
    public bool KeepDetail { get; init; } = true;
    /// <summary>
    /// Keep the ICON-D2 wind (all model levels) and temperature in full resolution on the window of the ridge forecast
    /// (<see cref="SlopeSite"/>): about 10 more model-level files per ICON-D2 hour.
    /// </summary>
    public bool SlopeForecast { get; init; } = true;
    /// <summary>
    /// Points (lat, lon) with a vertical profile for the meteogram (the aerodromes), asked at the start of every update;
    /// the profile is that of the 5 km cell containing the point. Null or empty = no profiles (nothing more downloaded).
    /// Per ICON hour about 3 × 17 model-level files (t, qv, clc up to ~4 km above ground) + ~9 (clc up to 10 km) + ps.
    /// </summary>
    public Func<IReadOnlyList<(double Lat, double Lon)>>? ProfilePoints { get; init; }
    /// <summary>Profiles reach up to this height (m AMSL): cloud cover only above <see cref="ProfileDetailAgl"/>.</summary>
    public int ProfileTop { get; init; } = 10_000; // the meteogram cloud panel shows the whole troposphere
    /// <summary>Up to this mean height above ground (m) the profile has temperature, humidity, wind and cloud cover on every wind level.</summary>
    public int ProfileDetailAgl { get; init; } = 4_000;
    /// <summary>Folder for processed 5 km fields (not raw GRIB).</summary>
    public string CacheDirectory { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meteo", "cache");
}

/// <summary>All fields of one valid hour on the forecast grid.</summary>
public sealed class ForecastHour
{
    public required DateTime ValidUtc { get; init; }
    public required string Model { get; init; }
    public required DateTime RunUtc { get; init; }
    public Dictionary<string, float[]> Fields { get; init; } = new();

    public float[]? Get(string name) => Fields.TryGetValue(name, out var f) ? f : null;

    /// <summary>Averaging step of radiation / fluxes / precipitation: 3 h for ICON-EU beyond +78 h, otherwise 1 h.</summary>
    public int StepHours => Model == "ICON-EU" && (ValidUtc - RunUtc).TotalHours > 78 ? 3 : 1;
}

public sealed class ForecastRun
{
    public required GridDefinition Grid { get; init; }
    public required DateTime CreatedUtc { get; init; }
    public required IReadOnlyList<int> WindHeights { get; init; }
    /// <summary>Window of the ICON-D2 lat/lon grid over the forecast area that holds the <see cref="FieldNames.Detail"/> fields; null = none.</summary>
    public LatLonWindow? DetailWindow { get; init; }
    public List<ForecastHour> Hours { get; init; } = new();
}

public sealed record ForecastProgress(string Message, int Done, int Total, long BytesDownloaded);
