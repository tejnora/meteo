using Meteo.Core.Geo;
using Xunit;

namespace Meteo.Core.Tests;

public class NativeGridTests
{
    // cells on a slightly shifted 0.03° lattice over 14–16 E, 49–50 N; value = cell index
    private static (float[] Lat, float[] Lon) Cells()
    {
        var lat = new List<float>(); var lon = new List<float>();
        for (double y = 49.005; y < 50; y += 0.03)
            for (double x = 14.005; x < 16; x += 0.03) { lat.Add((float)y); lon.Add((float)x); }
        return (lat.ToArray(), lon.ToArray());
    }

    [Fact]
    public void TakesTheNearestCellOnTheFormerLattice()
    {
        var (lat, lon) = Cells();
        var r = new NativeRegridder(lat, lon, (14.3, 15.7, 49.3, 49.7), 0.02, 2.5);
        Assert.Equal(14.3, r.Lon0, 9);
        Assert.Equal(49.3, r.Lat0, 9);
        var values = Enumerable.Range(0, lat.Length).Select(i => (float)i).ToArray();
        var g = r.ToGrid(values);
        Assert.Equal(r.Ni * r.Nj, g.Values.Length);
        for (int j = 0; j < g.Nj; j += 7)
            for (int i = 0; i < g.Ni; i += 5)
            {
                double x = g.Lon0 + i * g.DLon, y = g.Lat0 + j * g.DLat;
                int c = (int)g.Values[j * g.Ni + i];
                double d = Dist(lat[c], lon[c], y, x);
                // no other cell is nearer
                Assert.True(Enumerable.Range(0, lat.Length).All(q => Dist(lat[q], lon[q], y, x) >= d - 1e-9));
            }
    }

    [Fact]
    public void OutsideTheModelDomainIsNaN()
    {
        var (lat, lon) = Cells();
        var r = new NativeRegridder(lat, lon, (15.5, 16.5, 49.4, 49.6), 0.02, 2.5);
        var g = r.ToGrid(new float[lat.Length]);
        int row = (int)Math.Round((49.5 - g.Lat0) / g.DLat);
        Assert.Equal(0f, g.Values[row * g.Ni + (int)Math.Round((15.9 - g.Lon0) / g.DLon)]);
        Assert.True(float.IsNaN(g.Values[row * g.Ni + (int)Math.Round((16.3 - g.Lon0) / g.DLon)]));
        Assert.Throws<ArgumentException>(() => r.ToGrid(new float[3]));
    }

    private static double Dist(double lat1, double lon1, double lat2, double lon2)
    {
        double c = Math.Cos(lat2 * Math.PI / 180);
        return Math.Pow((lon1 - lon2) * c, 2) + Math.Pow(lat1 - lat2, 2);
    }
}
