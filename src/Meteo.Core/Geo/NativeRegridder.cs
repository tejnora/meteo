using Meteo.Core.Grib;

namespace Meteo.Core.Geo;

/// <summary>
/// Maps fields of the native (triangular) ICON grid onto a regular lat/lon grid over a box – the former regular DWD
/// grids (ICON-D2 0.02°, ICON-EU 0.0625°), so everything downstream keeps working with <see cref="LatLonGrid"/>.
/// Each regular point takes the value of the nearest model cell (exact for categorical fields such as ww or the
/// soil type; the model cells are about as large as the regular step). Points farther than a limit from every cell
/// lie outside the model domain and get NaN, as in the former regular files.
/// </summary>
public sealed class NativeRegridder
{
    private const double KmPerDeg = 111.195;
    private readonly int[] _index; // nearest cell of every regular point, -1 = outside the model domain

    public int CellCount { get; }
    public double Lon0 { get; }
    public double Lat0 { get; }
    public double Step { get; }
    public int Ni { get; }
    public int Nj { get; }

    /// <param name="clat">Cell latitudes (degrees), in the order of the model fields.</param>
    /// <param name="clon">Cell longitudes (degrees).</param>
    /// <param name="box">Lon/lat box to cover; its edges are put on multiples of <paramref name="step"/>.</param>
    public NativeRegridder(float[] clat, float[] clon, (double West, double East, double South, double North) box, double step, double maxDistanceKm)
    {
        if (clat.Length != clon.Length) throw new ArgumentException("CLAT and CLON differ in size.");
        CellCount = clat.Length;
        Step = step;
        // the lattice of the former DWD grids: multiples of the step (windows cut from it stay aligned)
        int i0 = (int)Math.Floor(box.West / step), i1 = (int)Math.Ceiling(box.East / step);
        int j0 = (int)Math.Floor(box.South / step), j1 = (int)Math.Ceiling(box.North / step);
        Lon0 = i0 * step; Lat0 = j0 * step; Ni = i1 - i0 + 1; Nj = j1 - j0 + 1;

        // cells near the box in bins of a size that holds the search radius
        double margin = maxDistanceKm / KmPerDeg / Math.Cos(Math.Max(Math.Abs(box.South), Math.Abs(box.North)) * Math.PI / 180) + step;
        double bin = Math.Max(margin, step * 2);
        double west = box.West - margin, south = box.South - margin;
        int bx = (int)Math.Ceiling((box.East + margin - west) / bin) + 1, by = (int)Math.Ceiling((box.North + margin - south) / bin) + 1;
        var bins = new List<int>?[bx * by];
        for (int c = 0; c < CellCount; c++)
        {
            int x = (int)Math.Floor((clon[c] - west) / bin), y = (int)Math.Floor((clat[c] - south) / bin);
            if (x < 0 || y < 0 || x >= bx || y >= by) continue;
            (bins[y * bx + x] ??= new List<int>()).Add(c);
        }

        _index = new int[Ni * Nj];
        double max2 = maxDistanceKm * maxDistanceKm;
        for (int j = 0; j < Nj; j++)
        {
            double lat = Lat0 + j * step, cos = Math.Cos(lat * Math.PI / 180);
            int y = (int)Math.Floor((lat - south) / bin);
            for (int i = 0; i < Ni; i++)
            {
                double lon = Lon0 + i * step;
                int x = (int)Math.Floor((lon - west) / bin);
                int best = -1; double bestD = max2;
                for (int yy = Math.Max(0, y - 1); yy <= Math.Min(by - 1, y + 1); yy++)
                    for (int xx = Math.Max(0, x - 1); xx <= Math.Min(bx - 1, x + 1); xx++)
                    {
                        if (bins[yy * bx + xx] is not { } cells) continue;
                        foreach (int c in cells)
                        {
                            double dx = (clon[c] - lon) * cos * KmPerDeg, dy = (clat[c] - lat) * KmPerDeg;
                            double d = dx * dx + dy * dy;
                            if (d < bestD) { bestD = d; best = c; }
                        }
                    }
                _index[j * Ni + i] = best;
            }
        }
    }

    /// <summary>The field on the regular grid (rows south → north).</summary>
    public LatLonGrid ToGrid(Grib2Field field) => ToGrid(field.Values);

    public LatLonGrid ToGrid(float[] cellValues)
    {
        if (cellValues.Length != CellCount)
            throw new ArgumentException($"The field has {cellValues.Length} cells, the grid {CellCount}.");
        var v = new float[_index.Length];
        for (int k = 0; k < v.Length; k++) v[k] = _index[k] < 0 ? float.NaN : cellValues[_index[k]];
        return new LatLonGrid(Ni, Nj, Lat0, Lon0, Step, Step, v);
    }

    /// <summary>Lon/lat box of a projected grid (its curved edges sampled) plus a margin in degrees.</summary>
    public static (double West, double East, double South, double North) BoxOf(GridDefinition grid, double marginDeg, UtmProjection? projection = null)
    {
        var proj = projection ?? UtmProjection.Zone33;
        double w = double.MaxValue, e = double.MinValue, s = double.MaxValue, n = double.MinValue;
        const int steps = 32;
        for (int k = 0; k <= steps; k++)
            foreach (var (x, y) in new[]
                     {
                         (grid.X0 + (grid.X1 - grid.X0) * k / steps, grid.Y0), (grid.X0 + (grid.X1 - grid.X0) * k / steps, grid.Y1),
                         (grid.X0, grid.Y0 + (grid.Y1 - grid.Y0) * k / steps), (grid.X1, grid.Y0 + (grid.Y1 - grid.Y0) * k / steps),
                     })
            {
                var (lon, lat) = proj.Inverse(x, y);
                w = Math.Min(w, lon); e = Math.Max(e, lon); s = Math.Min(s, lat); n = Math.Max(n, lat);
            }
        return (w - marginDeg, e + marginDeg, s - marginDeg, n + marginDeg);
    }
}
