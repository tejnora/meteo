using NetTopologySuite.Geometries;

namespace Meteo.Core.Vector;

/// <summary>
/// What can be displayed. <see cref="Height"/> is used by <see cref="LayerType.Wind"/> (0 = 10 m above ground, otherwise
/// m AMSL) and <see cref="LayerType.Slope"/> (height of the slice, m AMSL).
/// </summary>
public readonly record struct LayerKind(LayerType Type, int Height = 0)
{
    public static LayerKind CloudLow => new(LayerType.CloudLow);
    public static LayerKind CloudMid => new(LayerType.CloudMid);
    public static LayerKind CloudHigh => new(LayerType.CloudHigh);
    public static LayerKind CloudTotal => new(LayerType.CloudTotal);
    public static LayerKind CloudBase => new(LayerType.CloudBase);
    public static LayerKind Showers => new(LayerType.Showers);
    public static LayerKind Wind(int heightAmsl = 0) => new(LayerType.Wind, heightAmsl);
    public static LayerKind Temperature2m => new(LayerType.Temperature2m);
    public static LayerKind PrecipPast => new(LayerType.PrecipPast);
    public static LayerKind SoilMoisture => new(LayerType.SoilMoisture);
    public static LayerKind Slope(int heightAmsl) => new(LayerType.Slope, heightAmsl);

    /// <summary>Thermal layers computed on the 1 km grid by <see cref="Physics.ThermalModel"/>.</summary>
    public bool IsThermal => Type >= LayerType.ThermalStrength;
    /// <summary>Layer describes a whole day (hour is ignored).</summary>
    public bool IsDaily => Type is LayerType.ThermalEnd or LayerType.SolarDaily;

    public string DisplayName => Type switch
    {
        LayerType.CloudLow => "Nízká oblačnost",
        LayerType.CloudMid => "Střední oblačnost",
        LayerType.CloudHigh => "Vysoká oblačnost",
        LayerType.CloudTotal => "Celková oblačnost (nízká, střední i vysoká)",
        LayerType.CloudBase => "Výška základny oblačnosti nad terénem (≥ 5/8)",
        LayerType.Showers => "Srážky, přeháňky a bouřky",
        LayerType.Wind => Height == 0 ? "Vítr 10 m nad zemí" : $"Vítr {Height} m n. m.",
        LayerType.Temperature2m => "Teplota 2 m nad zemí",
        LayerType.PrecipPast => "Srážky za posledních 48 h",
        LayerType.SoilMoisture => "Vlhkost půdy (0–9 cm)",
        LayerType.Slope => $"Svah {Height} m n. m. – stoupání, vítr, stopa",
        LayerType.ThermalStrength => "Síla termiky (W*)",
        LayerType.ThermalCeiling => "Výška termiky / základny Cu",
        LayerType.Overdevelopment => "Riziko přerůstání do přeháněk",
        LayerType.Spreading => "Riziko rozlití kumulů (Sc)",
        LayerType.ThermalEnd => "Konec použitelné termiky",
        LayerType.Lee => "Závětří",
        LayerType.Convergence => "Konvergence v mezní vrstvě",
        LayerType.SolarRadiation => "Sluneční energie dopadající na terén",
        LayerType.SolarDaily => "Denní součet sluneční energie (07–19 h)",
        LayerType.FlightPlan => "Plánování letu – termika, oblaka, rizika",
        _ => Type.ToString(),
    };
}

public enum LayerType
{
    CloudLow, CloudMid, CloudHigh,
    /// <summary>All cloud together: low, middle and high combined with random overlap of the levels.</summary>
    CloudTotal,
    /// <summary>Height above the ground of the base of the lowest cloud covering more than half of the sky (0 = in cloud, e.g. on hills).</summary>
    CloudBase,
    Showers, Wind, Temperature2m,
    /// <summary>Rain of the last 48 h (24 h in the point value) – wet ground slows the start of thermals.</summary>
    PrecipPast,
    /// <summary>Soil moisture index of the top soil: the sun first evaporates the water before it heats the air.</summary>
    SoilMoisture,
    /// <summary>Ridge forecast Horušice – Podmoklany: slice at a height AMSL (lift, wind, showers, ideal track).</summary>
    Slope,
    // keep the thermal layers last: LayerKind.IsThermal compares with ThermalStrength
    ThermalStrength, ThermalCeiling, Overdevelopment, Spreading, ThermalEnd, Lee, Convergence,
    SolarRadiation, SolarDaily,
    /// <summary>Combined planning view: thermal quality, cloud symbols (Cu / Sc / Cb), overdevelopment and convergence outlines.</summary>
    FlightPlan,
}

public enum SymbolKind
{
    /// <summary>Usable thermals without cumulus (blue thermals).</summary>
    Blue,
    /// <summary>Cumulus thermals.</summary>
    Cumulus,
    /// <summary>Cumulus spreading out into stratocumulus (shading).</summary>
    Stratocumulus,
    /// <summary>Towering cumulus (congestus): overdevelopment risk without precipitation yet.</summary>
    Congestus,
    /// <summary>Showers / thunderstorms in the model.</summary>
    Cumulonimbus,
}

/// <summary>
/// Point symbol drawn at a constant screen size. <see cref="I"/>/<see cref="J"/> are indices on the regular symbol lattice
/// so a renderer can thin the symbols out consistently when zoomed out (e.g. keep only even indices).
/// <see cref="Amount"/> is 1–3 for cumulus (few / scattered / many clouds); for cumulonimbus 1 = showers, 2 = thunderstorm.
/// </summary>
public sealed record MapSymbol(double X, double Y, SymbolKind Kind, int I, int J, int Amount = 1);

/// <summary>
/// A styled polygon. Colours are "#RRGGBB" strings so the library stays UI-framework neutral.
/// <see cref="Hatch"/> = colour of diagonal hatching drawn over the area (keeps the layer below visible);
/// <see cref="HatchSpacing"/> is the distance of the hatch lines in screen pixels; <see cref="HatchBackslash"/> draws "\" instead of "/".
/// </summary>
public sealed record StyledPolygon(Geometry Geometry, string? Fill, string? Stroke = null, double StrokeWidth = 1, bool Dashed = false, double Value = double.NaN,
    string? Hatch = null, double HatchSpacing = 8, bool HatchBackslash = false);

public sealed record StyledLine(Geometry Geometry, string Stroke, double Width, bool Dashed = false);

/// <summary>Wind at a point. U/V are map (grid) oriented, m/s.</summary>
public sealed record WindArrow(double X, double Y, double U, double V)
{
    public double SpeedMs => Math.Sqrt(U * U + V * V);
    public double SpeedKmh => SpeedMs * 3.6;
    /// <summary>Meteorological direction the wind blows FROM, degrees clockwise from map north.</summary>
    public double FromDirection => (Math.Atan2(-U, -V) * 180 / Math.PI + 360) % 360;
}

public sealed record LegendItem(string Color, string Label);

/// <summary>
/// A renderable vector layer. Geometries are in UTM 33N metres. Polygons are listed in drawing order;
/// filled contour polygons are cumulative (value &gt;= level), so later polygons are drawn on top of earlier ones.
/// </summary>
public sealed class VectorLayer
{
    public required string Title { get; init; }
    public string? Subtitle { get; init; }
    /// <summary>Suggested opacity of the whole polygon group.</summary>
    public double Opacity { get; init; } = 1;
    public List<StyledPolygon> Polygons { get; } = new();
    public List<StyledLine> Lines { get; } = new();
    public List<WindArrow> Arrows { get; } = new();
    public List<MapSymbol> Symbols { get; } = new();
    /// <summary>Distance of neighbouring symbols on their lattice (m).</summary>
    public double SymbolSpacing { get; init; }
    public List<LegendItem> Legend { get; } = new();
    /// <summary>Area the layer covers when it is smaller than the forecast grid (lon/lat), so a map can zoom to it.</summary>
    public (double West, double South, double East, double North)? Bounds { get; init; }
}
