using Meteo.Core.Geo;

namespace Meteo.Core.Model;

/// <summary>
/// The ridge forecast area: the north-east facing edge of Železné hory between Horušice and Podmoklany (Podhořany, LKPN).
/// The wind of ICON-D2 is kept in full model resolution on a small lat/lon window around it (all model levels up to
/// <see cref="TopAmsl"/>), the terrain comes from a 100 m DEM (<see cref="SlopeTerrain"/>).
/// </summary>
public static class SlopeSite
{
    public const string Name = "Svah Podhořany";

    /// <summary>Ends of the ridge (lon, lat).</summary>
    public static readonly (double Lon, double Lat) Start = (15.4290, 49.9966);  // Horušice
    public static readonly (double Lon, double Lat) End = (15.7716, 49.7205);    // Podmoklany

    /// <summary>Lon/lat box of the model window (a margin around the 100 m terrain grid).</summary>
    public const double West = 15.10, East = 16.10, South = 49.63, North = 50.11;

    /// <summary>100 m terrain grid (UTM 33N) covering about 15.15–16.05° E, 49.66–50.08° N.</summary>
    public static GridDefinition TerrainGrid { get; } = new(510_000, 5_500_000, 100, 660, 480);

    /// <summary>Heights of the slices (m AMSL).</summary>
    public static IReadOnlyList<int> Heights { get; } = Enumerable.Range(0, 11).Select(k => 300 + 50 * k).ToArray();

    /// <summary>Model levels are kept up to this height (m AMSL) everywhere in the window.</summary>
    public const double TopAmsl = 1600;

    // ---- fields of a forecast hour (ICON-D2 only), all on the window: level i counts from the ground upwards ----

    /// <summary>[Lon0, Lat0, DLon, DLat, Ni, Nj] of the window on the ICON-D2 grid.</summary>
    public const string WindowField = "slope.win";
    public static string Z(int level) => $"slope.z.{level}";
    /// <summary>Wind towards true east / north (m/s).</summary>
    public static string U(int level) => $"slope.u.{level}";
    public static string V(int level) => $"slope.v.{level}";
    /// <summary>Temperature (K); present only on some levels.</summary>
    public static string T(int level) => $"slope.t.{level}";

    public static bool HasData(ForecastHour hour) => hour.Get(WindowField) is { Length: 6 } && hour.Get(U(0)) != null;

    public static LatLonWindow? Window(ForecastHour hour) =>
        hour.Get(WindowField) is { Length: 6 } w ? new LatLonWindow(w[0], w[1], w[2], w[3], (int)w[4], (int)w[5]) : null;

    public static float[] Encode(LatLonWindow w) => [(float)w.Lon0, (float)w.Lat0, (float)w.DLon, (float)w.DLat, w.Ni, w.Nj];
}
