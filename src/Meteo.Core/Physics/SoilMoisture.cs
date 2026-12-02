namespace Meteo.Core.Physics;

/// <summary>
/// Soil moisture index from the ICON soil water content (w_so) and soil type, as in the TERRA soil model:
/// SMI = (θ − θ_pwp) / (θ_fc − θ_pwp), θ = volumetric water content. 0 = wilting point, 1 = field capacity.
/// Checked against the ICON-D2 "smi" product (RMSE 0.02); computed here because ICON-EU publishes only w_so.
/// </summary>
public static class SoilMoisture
{
    /// <summary>Tops of the soil layers used (cm) – together the top 9 cm, which dry out within days after rain.</summary>
    public static readonly int[] LayerTopsCm = [0, 1, 3];
    private static readonly double[] Thickness = [0.01, 0.02, 0.06]; // m
    private static readonly double TotalThickness = Thickness.Sum();

    // TERRA soil types 3–8: sand, sandy loam, loam, loamy clay, clay, peat (1 ice, 2 rock, 9/10 sea → no index)
    private static readonly double[] FieldCapacity = [0, 0, 0, 0.196, 0.260, 0.340, 0.370, 0.463, 0.763];
    private static readonly double[] WiltingPoint = [0, 0, 0, 0.042, 0.100, 0.110, 0.185, 0.257, 0.265];

    /// <param name="waterContent">w_so (kg/m²) of the layers <see cref="LayerTopsCm"/>, same grid as <paramref name="soilType"/>.</param>
    public static float[] Index(IReadOnlyList<float[]> waterContent, float[] soilType)
    {
        var r = new float[soilType.Length];
        for (int k = 0; k < r.Length; k++)
        {
            int t = float.IsFinite(soilType[k]) ? (int)Math.Round(soilType[k]) : 0;
            if (t < 3 || t > 8) { r[k] = float.NaN; continue; }
            double water = 0;
            for (int l = 0; l < waterContent.Count; l++) water += waterContent[l][k];
            double theta = water / 1000.0 / TotalThickness;
            r[k] = float.IsFinite((float)theta) ? (float)((theta - WiltingPoint[t]) / (FieldCapacity[t] - WiltingPoint[t])) : float.NaN;
        }
        return r;
    }
}
