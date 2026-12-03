namespace Meteo.Core.Geo;

/// <summary>
/// A window cut out of a regular lat/lon model grid (e.g. ICON-D2 0.02°) – the values are kept exactly as published,
/// without resampling. Row 0 lies at <see cref="Lat0"/>, column 0 at <see cref="Lon0"/>; <see cref="DLat"/> is signed.
/// </summary>
public sealed record LatLonWindow(double Lon0, double Lat0, double DLon, double DLat, int Ni, int Nj)
{
    public int Count => Ni * Nj;

    /// <summary>
    /// The window of <paramref name="source"/> covering the lon/lat box of <paramref name="grid"/> plus a margin,
    /// clipped to the source extent; null when they do not overlap.
    /// </summary>
    public static LatLonWindow? Covering(LatLonGrid source, GridDefinition grid, double marginDeg = 0.06)
    {
        double w = double.MaxValue, e = double.MinValue, s = double.MaxValue, n = double.MinValue;
        const int steps = 32; // the UTM rectangle is curved in lon/lat – sample its edges
        for (int k = 0; k <= steps; k++)
            foreach (var (x, y) in new[]
                     {
                         (grid.X0 + (grid.X1 - grid.X0) * k / steps, grid.Y0), (grid.X0 + (grid.X1 - grid.X0) * k / steps, grid.Y1),
                         (grid.X0, grid.Y0 + (grid.Y1 - grid.Y0) * k / steps), (grid.X1, grid.Y0 + (grid.Y1 - grid.Y0) * k / steps),
                     })
            {
                var (lon, lat) = UtmProjection.Zone33.Inverse(x, y);
                w = Math.Min(w, lon); e = Math.Max(e, lon); s = Math.Min(s, lat); n = Math.Max(n, lat);
            }
        w -= marginDeg; e += marginDeg; s -= marginDeg; n += marginDeg;

        int i0 = Math.Max(0, (int)Math.Floor((w - source.Lon0) / source.DLon));
        int i1 = Math.Min(source.Ni - 1, (int)Math.Ceiling((e - source.Lon0) / source.DLon));
        // rows may run south→north (DLat > 0) or north→south
        double ja = (s - source.Lat0) / source.DLat, jb = (n - source.Lat0) / source.DLat;
        int j0 = Math.Max(0, (int)Math.Floor(Math.Min(ja, jb)));
        int j1 = Math.Min(source.Nj - 1, (int)Math.Ceiling(Math.Max(ja, jb)));
        if (i1 <= i0 || j1 <= j0) return null;
        return new LatLonWindow(source.Lon0 + i0 * source.DLon, source.Lat0 + j0 * source.DLat, source.DLon, source.DLat, i1 - i0 + 1, j1 - j0 + 1);
    }

    /// <summary>The window of <paramref name="source"/> covering a lon/lat box (clipped to the source); null when outside.</summary>
    public static LatLonWindow? ForBox(LatLonGrid source, double west, double east, double south, double north)
    {
        int i0 = Math.Max(0, (int)Math.Floor((west - source.Lon0) / source.DLon));
        int i1 = Math.Min(source.Ni - 1, (int)Math.Ceiling((east - source.Lon0) / source.DLon));
        double ja = (south - source.Lat0) / source.DLat, jb = (north - source.Lat0) / source.DLat;
        int j0 = Math.Max(0, (int)Math.Floor(Math.Min(ja, jb)));
        int j1 = Math.Min(source.Nj - 1, (int)Math.Ceiling(Math.Max(ja, jb)));
        if (i1 <= i0 || j1 <= j0) return null;
        return new LatLonWindow(source.Lon0 + i0 * source.DLon, source.Lat0 + j0 * source.DLat, source.DLon, source.DLat, i1 - i0 + 1, j1 - j0 + 1);
    }

    /// <summary>The values of the window from a source field on the same model grid.</summary>
    public float[] Cut(LatLonGrid source)
    {
        int di = (int)Math.Round((Lon0 - source.Lon0) / source.DLon), dj = (int)Math.Round((Lat0 - source.Lat0) / source.DLat);
        if (Math.Abs(source.DLon - DLon) > 1e-9 || Math.Abs(source.DLat - DLat) > 1e-9 || di < 0 || dj < 0 || di + Ni > source.Ni || dj + Nj > source.Nj)
            throw new ArgumentException("The field is not on the grid of this window.");
        var r = new float[Count];
        for (int j = 0; j < Nj; j++)
            Array.Copy(source.Values, (dj + j) * source.Ni + di, r, j * Ni, Ni);
        return r;
    }

    /// <summary>Bilinear sample of window values; NaN outside the window or when a corner is missing.</summary>
    public float Sample(float[] values, double lon, double lat)
    {
        double fi = (lon - Lon0) / DLon, fj = (lat - Lat0) / DLat;
        int i0 = (int)Math.Floor(fi), j0 = (int)Math.Floor(fj);
        if (i0 < 0 || j0 < 0 || i0 >= Ni - 1 || j0 >= Nj - 1) return float.NaN;
        double tx = fi - i0, ty = fj - j0;
        int k = j0 * Ni + i0;
        float v00 = values[k], v10 = values[k + 1], v01 = values[k + Ni], v11 = values[k + Ni + 1];
        return (float)((1 - ty) * ((1 - tx) * v00 + tx * v10) + ty * ((1 - tx) * v01 + tx * v11));
    }
}
