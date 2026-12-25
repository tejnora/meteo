namespace Meteo.Core.Styling;

/// <summary>A stepped colour scale: colour i applies to values &gt;= Levels[i].</summary>
public sealed record ColorScale(string Title, string Unit, double[] Levels, string[] Colors, string[] Labels)
{
    /// <summary>
    /// Cloud cover like the sky seen from below: the more cloud, the whiter; a clear sky is dark slate (otherwise white
    /// clouds would not show on the light base map). The first level is below 0 so that the whole grid is filled.
    /// </summary>
    public static ColorScale Clouds { get; } = new("Oblačnost", "%",
        new[] { -1, 12.5, 37.5, 62.5, 87.5 },
        new[] { "#5E6E7E", "#8592A0", "#AEB8C3", "#D7DDE3", "#FFFFFF" },
        new[] { "jasno < 1/8", "FEW ≥ 1/8", "SCT ≥ 3/8", "BKN ≥ 5/8", "OVC ≥ 7/8" });

    /// <summary>Cloud base above the ground (≥ 5/8): the lower, the more dangerous – red in cloud and fog.</summary>
    public static ColorScale CloudBase { get; } = new("Základna oblačnosti", "m nad terénem",
        new double[] { -1, 100, 300, 600, 1000, 1500, 2500 },
        new[] { "#B71C1C", "#E64A19", "#F9A825", "#D4E157", "#7CB342", "#4FC3F7", "#BBDEFB" },
        new[] { "< 100 m – v oblacích / mlha", "100–300 m", "300–600 m", "600–1000 m", "1000–1500 m", "1500–2500 m", "≥ 2500 m" });

    /// <summary>Precipitation rate of the previous hour (all precipitation; showers are hatched over it).</summary>
    public static ColorScale ShowerRate { get; } = new("Srážky", "mm/h",
        new[] { 0.1, 0.5, 1, 2, 5, 10 },
        new[] { "#A6D8F7", "#4FA9E8", "#1F6FD1", "#2DB34A", "#F2C318", "#E0412D" },
        new[] { "0,1", "0,5", "1", "2", "5", "≥ 10 mm/h" });

    public static ColorScale PrecipSum { get; } = new("Srážky", "mm",
        new double[] { 1, 3, 5, 10, 20, 30, 50 },
        new[] { "#D6ECFA", "#A6D8F7", "#6CB8EE", "#3189DD", "#1F5FBF", "#5B3CB0", "#8E2A9E" },
        new[] { "1", "3", "5", "10", "20", "30", "≥ 50 mm" });

    /// <summary>Soil moisture index: 0 = wilting point, 1 = field capacity; the first level covers the whole area.</summary>
    public static ColorScale SoilMoisture { get; } = new("Vlhkost půdy", "",
        new[] { -10, 0.3, 0.5, 0.7, 0.85, 1.0, 1.15 },
        new[] { "#C8A165", "#DCC48E", "#EDE3B5", "#C7E3C1", "#8CCBC4", "#4A9FCB", "#2259A6" },
        new[] { "< 30 % – suchá", "30 %", "50 %", "70 %", "85 %", "≥ 100 % – nasycená (polní kapacita)", "≥ 115 % – podmáčená" });

    public static ColorScale WindSpeed { get; } = new("Rychlost větru", "km/h",
        new double[] { 10, 20, 30, 40, 50, 60, 75 },
        new[] { "#E3F2E1", "#B9E2B0", "#8CCF84", "#F5E27A", "#F3B04F", "#E8743B", "#C9393A" },
        new[] { "10", "20", "30", "40", "50", "60", "≥ 75 km/h" });

    /// <summary>Temperature; the first level (-100) covers the whole area so the layer has no holes.</summary>
    public static ColorScale Temperature { get; } = new("Teplota 2 m", "°C",
        new double[] { -100, -10, -5, 0, 5, 10, 15, 20, 25, 30, 35 },
        new[] { "#5E3C99", "#3F5FBF", "#4A90D9", "#7FC3E8", "#B8E3D0", "#DDEFA8", "#F5E07A", "#F6B24F", "#EE7A3A", "#D8432C", "#A8132A" },
        new[] { "< -10 °C", "-10", "-5", "0", "5", "10", "15", "20", "25", "30", "≥ 35 °C" });

    public static ColorScale ThermalStrength { get; } = new("Síla termiky W*", "m/s",
        new[] { 0.5, 1.0, 1.5, 2.0, 2.5, 3.0, 4.0 },
        new[] { "#FFF7BC", "#FEE391", "#FEC44F", "#FE9929", "#EC7014", "#CC4C02", "#8C2D04" },
        new[] { "0,5", "1,0", "1,5", "2,0", "2,5", "3,0", "≥ 4 m/s" });

    public static ColorScale ThermalCeiling { get; } = new("Výška termiky", "m n. m.",
        new double[] { 600, 800, 1000, 1200, 1400, 1600, 1800, 2000, 2400, 2800 },
        new[] { "#E8F1FA", "#CFE3F3", "#B0D2EC", "#8FBFE3", "#6DAAD8", "#4E94CB", "#3A7DBA", "#2D67A4", "#24528C", "#1C3F72" },
        new[] { "600", "800", "1000", "1200", "1400", "1600", "1800", "2000", "2400", "≥ 2800 m" });

    public static ColorScale Overdevelopment { get; } = new("Riziko přerůstání", "%",
        new[] { 0.2, 0.4, 0.6, 0.8 },
        new[] { "#FFE9A8", "#FDB863", "#E66101", "#B2182B" },
        new[] { "20 %", "40 %", "60 %", "≥ 80 %" });

    public static ColorScale Spreading { get; } = new("Riziko rozlití", "%",
        new[] { 0.2, 0.4, 0.6, 0.8 },
        new[] { "#E0E0E0", "#BDBDBD", "#8C8C8C", "#5A5A5A" },
        new[] { "20 %", "40 %", "60 %", "≥ 80 %" });

    public static ColorScale ThermalEnd { get; } = new("Konec termiky", "h",
        new double[] { 10, 12, 13, 14, 15, 16, 17, 18 },
        new[] { "#D73027", "#F46D43", "#FDAE61", "#FEE08B", "#D9EF8B", "#A6D96A", "#66BD63", "#1A9850" },
        new[] { "do 11 h", "12 h", "13 h", "14 h", "15 h", "16 h", "17 h", "≥ 18 h" });

    public static ColorScale Lee { get; } = new("Závětří", "",
        new[] { 0.25, 0.5, 0.75 },
        new[] { "#FDD49E", "#FC8D59", "#D7301F" },
        new[] { "slabé", "střední", "silné" });

    /// <summary>Convergence in 10⁻⁴ s⁻¹.</summary>
    public static ColorScale Convergence { get; } = new("Konvergence", "10⁻⁴/s",
        new[] { 0.5, 1.0, 2.0 },
        new[] { "#D9C4E8", "#B48ED1", "#7B4AAE" },
        new[] { "slabá", "střední", "silná" });

    public static ColorScale SolarRadiation { get; } = new("Sluneční energie", "W/m²",
        new double[] { 25, 50, 100, 200, 300, 400, 500, 600, 700, 850 },
        new[] { "#2C2D54", "#47407A", "#6A4C93", "#9A5A8E", "#C66B7C", "#E5855F", "#F4A548", "#F9C74F", "#FBE38E", "#FFF7D1" },
        new[] { "25", "50", "100", "200", "300", "400", "500", "600", "700", "≥ 850 W/m²" });

    public static ColorScale SolarDaily { get; } = new("Denní součet", "kWh/m²",
        new[] { 0.25, 0.5, 1, 1.5, 2, 3, 4, 5, 6, 7 },
        new[] { "#2C2D54", "#47407A", "#6A4C93", "#9A5A8E", "#C66B7C", "#E5855F", "#F4A548", "#F9C74F", "#FBE38E", "#FFF7D1" },
        new[] { "0,25", "0,5", "1", "1,5", "2", "3", "4", "5", "6", "≥ 7 kWh/m²" });

    /// <summary>Thermal quality score of the planning view (≈ W* reduced by low ceiling, lee and spreading), m/s.</summary>
    public static ColorScale FlightQuality { get; } = new("Kvalita termiky", "m/s",
        new[] { 1.0, 1.6, 2.2 },
        new[] { "#FFF1A8", "#FDB54E", "#E4570B" },
        new[] { "slabá termika", "dobrá termika", "výborná termika" });

    /// <summary>Vertical air motion in a slice of the ridge forecast; the first level covers the whole slice.</summary>
    public static ColorScale SlopeLift { get; } = new("Stoupání / klesání vzduchu", "m/s",
        new[] { -100, -2, -1, -0.3, 0.3, 0.7, 1.2, 2, 3 },
        new[] { "#2C5AA0", "#5B8FD1", "#A9C8EC", "#F2F2F2", "#FFF3A6", "#FDD567", "#F9A13A", "#E8613A", "#B7262F" },
        new[] { "klesání > 2 m/s", "klesání 1–2", "klesání 0,3–1", "±0,3 m/s", "stoupání 0,3", "0,7", "1,2", "2", "≥ 3 m/s" });

    public const string SlopeTerrain = "#7A6A58";
    public const string SlopeArea = "#505050";
    public const string SlopeContour = "#6B4F2E";
    public const string SlopeCrest = "#3B2412";
    public const string SlopeDisruptionHatch = "#8E44AD";
    public const string SlopeShowerHatch = "#1F6FD1";
    /// <summary>Hatching of convective precipitation (showers) over the precipitation fill.</summary>
    public const string ShowerHatch = "#4A1F7A";
    /// <summary>Ideal track by lift: 0,5–1 / 1–2 / ≥ 2 m/s.</summary>
    public static readonly (double Min, string Color, double Width)[] SlopeTrack =
        [(0.5, "#00A8A8", 3), (1.0, "#007A7A", 4.5), (2.0, "#003D3D", 6)];

    public const string BlueThermalSymbol = "#1E6FD9";
    public const string CumulusSymbolFill = "#FFFFFF";
    public const string CumulusSymbolStroke = "#5B6B7C";
    public const string StratocumulusSymbolFill = "#9AA3AD";
    public const string StratocumulusSymbolStroke = "#4A525B";
    public const string CumulonimbusSymbolFill = "#3E4652";
    public const string CumulonimbusSymbolStroke = "#1E232A";
    public const string LightningFill = "#FFD400";
    public const string OverdevelopmentStroke = "#C2185B";
    public const string ConvergenceStroke = "#6A3D9A";
    public const string LeeHatch = "#D35400";

    public const string CumulusFill = "#59FFFFFF";
    public const string CumulusStroke = "#FFFFFF";

    /// <summary>Hypsometric tints; <see cref="ReliefBase"/> is used below the first level.</summary>
    public static ColorScale Relief { get; } = new("Nadmořská výška", "m",
        new double[] { 200, 300, 400, 500, 600, 700, 800, 900, 1000, 1200, 1400 },
        new[] { "#C4DDB0", "#D3E4B4", "#E1E8B8", "#ECE6B5", "#EADBA6", "#E3CC96", "#DABA86", "#CFA878", "#C3976D", "#B58866", "#A67B62" },
        new[] { "200", "300", "400", "500", "600", "700", "800", "900", "1000", "1200", "≥ 1400 m" });

    public const string ReliefBase = "#B5D3A2";
    public const string ThunderStroke = "#C2185B";
    public const string BorderMain = "#202020";
    public const string BorderOther = "#6E6E6E";
}
