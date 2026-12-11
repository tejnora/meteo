namespace Meteo.Core.Model;

/// <summary>
/// Vertical profiles of the meteogram, stored with each forecast hour for a few 5 km cells only (those of the
/// aerodromes, <see cref="ForecastOptions.ProfilePoints"/>). Every field holds <see cref="Slots"/> values per cell, from the
/// ground upwards, NaN-padded: [cell 0 level 0, cell 0 level 1, …, cell 1 level 0, …].
/// </summary>
public static class MeteogramProfile
{
    /// <summary>Indices of the grid cells (as floats) the profiles belong to.</summary>
    public const string Cells = "mg.cells";
    /// <summary>Height of the model level (m AMSL).</summary>
    public const string Z = "mg.z";
    /// <summary>Temperature (°C); NaN above the detailed part.</summary>
    public const string T = "mg.t";
    /// <summary>Relative humidity over water (%); NaN above the detailed part.</summary>
    public const string Rh = "mg.rh";
    /// <summary>Cloud cover of the model level (%).</summary>
    public const string Clc = "mg.clc";
    /// <summary>Wind towards true east / north (m/s); NaN above the detailed part.</summary>
    public const string U = "mg.u";
    public const string V = "mg.v";

    public const int Slots = 48;

    private static readonly string[] Values = [Z, T, Rh, Clc, U, V];

    /// <summary>
    /// Writes the profiles of one hour. <paramref name="levels"/> go from the ground upwards; <paramref name="get"/> returns a
    /// variable ("t" K, "qv" kg/kg, "clc" %, "u", "v" m/s) sampled at <paramref name="cells"/>, or null where it was not
    /// downloaded. The pressure for the humidity comes from <paramref name="ps"/> (Pa) integrated hydrostatically.
    /// </summary>
    public static void Store(IDictionary<string, float[]> fields, IReadOnlyList<int> cells, IReadOnlyList<int> levels,
        Func<int, float[]> heights, Func<string, int, float[]?> get, float[] ground, float[] ps)
    {
        int nc = cells.Count, nl = Math.Min(levels.Count, Slots);
        var res = Values.ToDictionary(v => v, _ => Enumerable.Repeat(float.NaN, nc * Slots).ToArray());
        const double G = 9.80665, Rd = 287.05;
        var z0 = levels.Take(nl).Select(heights).ToArray();
        for (int c = 0; c < nc; c++)
        {
            double p = ps[c], zPrev = ground[c], tPrev = double.NaN;
            for (int q = 0; q < nl; q++)
            {
                int lv = levels[q], o = c * Slots + q;
                float z = z0[q][c];
                res[Z][o] = z;
                if (get("clc", lv) is { } clc) res[Clc][o] = clc[c];
                if (get("u", lv) is { } u && get("v", lv) is { } v) { res[U][o] = u[c]; res[V][o] = v[c]; }
                if (get("t", lv) is not { } t) continue;
                double tk = t[c];
                // pressure at the level: hydrostatic from the surface with the mean temperature of the layer
                double tm = double.IsFinite(tPrev) ? 0.5 * (tk + tPrev) : tk;
                p *= Math.Exp(-G * (z - zPrev) / (Rd * tm));
                zPrev = z; tPrev = tk;
                res[T][o] = (float)(tk - 273.15);
                if (get("qv", lv) is { } qvs)
                {
                    double qv = Math.Max(0, qvs[c]);
                    double e = qv * p / (0.622 + 0.378 * qv) / 100;                  // vapour pressure (hPa)
                    double tc = tk - 273.15, es = 6.112 * Math.Exp(17.62 * tc / (243.12 + tc)); // saturation over water (Magnus)
                    res[Rh][o] = (float)Math.Clamp(100 * e / es, 0, 100);
                }
            }
        }
        fields[Cells] = cells.Select(c => (float)c).ToArray();
        foreach (var (name, values) in res) fields[name] = values;
    }

    /// <summary>Copies the profiles of cells outside the target's model domain (<paramref name="gap"/>) from <paramref name="source"/>.</summary>
    public static void FillGaps(ForecastHour target, ForecastHour source, bool[] gap)
    {
        if (target.Get(Cells) is not { } tc || source.Get(Cells) is not { } sc) return;
        for (int c = 0; c < tc.Length; c++)
        {
            int cell = (int)tc[c], s = Array.IndexOf(sc, tc[c]);
            if (s < 0 || cell < 0 || cell >= gap.Length || !gap[cell]) continue;
            foreach (var name in Values)
                if (target.Get(name) is { } dst && source.Get(name) is { } src)
                    Array.Copy(src, s * Slots, dst, c * Slots, Slots);
        }
    }

    /// <summary>The profile of one cell in an hour, null when the hour has none for it.</summary>
    public static MeteogramLevel[]? Read(ForecastHour hour, int cell)
    {
        if (hour.Get(Cells) is not { } cells) return null;
        int c = Array.IndexOf(cells, (float)cell);
        if (c < 0) return null;
        float F(string name, int q) => hour.Get(name) is { } f ? f[c * Slots + q] : float.NaN;
        var levels = new List<MeteogramLevel>();
        for (int q = 0; q < Slots; q++)
        {
            float z = F(Z, q);
            if (!float.IsFinite(z)) continue;
            levels.Add(new MeteogramLevel(z, F(T, q), F(Rh, q), F(Clc, q), F(U, q), F(V, q)));
        }
        return levels.Count > 0 ? levels.ToArray() : null;
    }
}

/// <summary>One model level of a meteogram profile (NaN = not available).</summary>
public readonly record struct MeteogramLevel(float Z, float T, float Rh, float Clc, float U, float V);

/// <summary>One hour of a meteogram: the profile and the surface / thermal values of the point. NaN = not available.</summary>
public sealed record MeteogramHour
{
    public required DateTime ValidUtc { get; init; }
    public required int LocalHour { get; init; }
    public required string Model { get; init; }
    public required DateTime RunUtc { get; init; }
    /// <summary>Model terrain of the 5 km cell (m AMSL) – the profile starts there.</summary>
    public float ModelTerrain { get; init; } = float.NaN;
    public MeteogramLevel[] Levels { get; init; } = [];
    public float Temperature2m { get; init; } = float.NaN;
    public float Dewpoint2m { get; init; } = float.NaN;
    /// <summary>Precipitation of the previous hour (mm/h), of it convective (showers), thunderstorm 0..1.</summary>
    public float Precip { get; init; } = float.NaN;
    public float Shower { get; init; } = float.NaN;
    public float Thunder { get; init; } = float.NaN;
    public float CloudLow { get; init; } = float.NaN;
    public float CloudMid { get; init; } = float.NaN;
    public float CloudHigh { get; init; } = float.NaN;
    /// <summary>10 m wind towards map (UTM grid) east / north (m/s); differs from true north by &lt; 3° over the country.</summary>
    public float Wind10U { get; init; } = float.NaN;
    public float Wind10V { get; init; } = float.NaN;
    /// <summary>Thermals of the 1 km cell of the point.</summary>
    public float WStar { get; init; } = float.NaN;
    public float ThermalTop { get; init; } = float.NaN;
    public float CloudBase { get; init; } = float.NaN;
    public float Ceiling { get; init; } = float.NaN;
    public float CumulusCover { get; init; } = float.NaN;
    /// <summary>Thermal quality of the planning view (m/s) and the expected climb of a glider (m/s).</summary>
    public float Quality { get; init; } = float.NaN;
    public float Climb { get; init; } = float.NaN;
    public float Overdevelopment { get; init; } = float.NaN;
    public float Storm { get; init; } = float.NaN;
    /// <summary>Terrain of the 1 km thermal cell (m AMSL).</summary>
    public float Terrain { get; init; } = float.NaN;
}
