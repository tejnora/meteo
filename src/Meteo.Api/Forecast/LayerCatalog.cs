using System.Globalization;
using Meteo.Core.Vector;

namespace Meteo.Api.Forecast;

/// <summary>Layer identifiers used in URLs ("FlightPlan", "Wind-1500", "Wind-0", "Slope-450") and their menu names and groups.</summary>
public static class LayerCatalog
{
    public static string Id(LayerKind k) => k.Type is LayerType.Wind or LayerType.Slope ? $"{k.Type}-{k.Height}" : k.Type.ToString();

    public static bool TryParse(string? id, out LayerKind kind)
    {
        kind = default;
        if (string.IsNullOrEmpty(id)) return false;
        var parts = id.Split('-', 2);
        if (!Enum.TryParse<LayerType>(parts[0], ignoreCase: false, out var type) || !Enum.IsDefined(type)) return false;
        int height = 0;
        if (parts.Length == 2 && (type is not (LayerType.Wind or LayerType.Slope) || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out height)))
            return false;
        // a slice of the ridge forecast needs its height
        if (type == LayerType.Slope && !Meteo.Core.Model.SlopeSite.Heights.Contains(height)) return false;
        kind = new LayerKind(type, height);
        return true;
    }

    /// <summary>Same menu as the WPF viewer.</summary>
    public static (string Name, string Group) Describe(LayerKind k) => k.Type switch
    {
        LayerType.CloudTotal => ("Celková", "Oblačnost"),
        LayerType.CloudBase => ("Min. výška oblačnosti", "Oblačnost"),
        LayerType.CloudLow => ("Nízká", "Oblačnost"),
        LayerType.CloudMid => ("Střední", "Oblačnost"),
        LayerType.CloudHigh => ("Vysoká", "Oblačnost"),
        LayerType.Showers => ("Přeháňky a bouřky", "Srážky"),
        LayerType.PrecipPast => ("Za posledních 48 h", "Srážky"),
        LayerType.SoilMoisture => ("Vlhkost půdy", "Srážky"),
        LayerType.Temperature2m => ("2 m nad zemí", "Teplota"),
        LayerType.FlightPlan => ("Plánování letu (vše dohromady)", "Termika"),
        LayerType.ThermalStrength => ("Síla (W*)", "Termika"),
        LayerType.ThermalCeiling => ("Výška / základna Cu", "Termika"),
        LayerType.ThermalEnd => ("Konec termiky (celý den)", "Termika"),
        LayerType.Overdevelopment => ("Riziko přerůstání", "Termika"),
        LayerType.Spreading => ("Riziko rozlití (Sc)", "Termika"),
        LayerType.Lee => ("Závětří", "Termika"),
        LayerType.Convergence => ("Konvergence", "Termika"),
        LayerType.SolarRadiation => ("Energie na terén (W/m²)", "Slunce"),
        LayerType.SolarDaily => ("Denní součet (kWh/m²)", "Slunce"),
        LayerType.Wind => (k.Height == 0 ? "10 m nad zemí" : $"{k.Height} m n. m.", "Vítr"),
        LayerType.Slope => ($"{k.Height} m n. m.", "Svah Podhořany"),
        _ => (k.DisplayName, ""),
    };
}
