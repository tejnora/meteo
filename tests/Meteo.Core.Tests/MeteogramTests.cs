using Meteo.Core.Model;

namespace Meteo.Core.Tests;

public class MeteogramTests
{
    private static ForecastHour Hour(Dictionary<string, float[]> fields) =>
        new() { ValidUtc = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc), Model = "ICON-D2", RunUtc = new DateTime(2026, 6, 1, 6, 0, 0, DateTimeKind.Utc), Fields = fields };

    /// <summary>Two cells, three levels (the top one with cloud cover only), standard atmosphere-like temperatures.</summary>
    private static Dictionary<string, float[]> Profiles(float qvFactor = 1, float tOffset = 0)
    {
        int[] levels = [60, 59, 58];
        var z = new Dictionary<int, float[]> { [60] = [300, 500], [59] = [1300, 1500], [58] = [6000, 6000] };
        var t = new Dictionary<int, float> { [60] = 288.15f + tOffset, [59] = 281.65f + tOffset };
        var values = new Dictionary<(string, int), float[]>();
        foreach (var lv in new[] { 60, 59 })
        {
            values[("t", lv)] = [t[lv], t[lv]];
            values[("qv", lv)] = [0.006f * qvFactor, 0.006f * qvFactor];
            values[("u", lv)] = [5, -3];
            values[("v", lv)] = [0, 4];
            values[("clc", lv)] = [0, 20];
        }
        values[("clc", 58)] = [80, 100];
        var fields = new Dictionary<string, float[]>();
        MeteogramProfile.Store(fields, [10, 42], levels, lv => z[lv], (n, lv) => values.GetValueOrDefault((n, lv)), [200, 400], [98_000, 96_000]);
        return fields;
    }

    [Fact]
    public void StoresAndReadsTheProfileOfACell()
    {
        var hour = Hour(Profiles());
        var p = MeteogramProfile.Read(hour, 42)!;
        Assert.Equal(3, p.Length);
        Assert.Equal(500, p[0].Z);
        Assert.Equal(15, p[0].T, 2);
        Assert.Equal(-3, p[0].U);
        Assert.Equal(4, p[0].V);
        Assert.Equal(20, p[1].Clc);
        // only cloud cover on the high level
        Assert.Equal(100, p[2].Clc);
        Assert.True(float.IsNaN(p[2].T) && float.IsNaN(p[2].Rh) && float.IsNaN(p[2].U));
        Assert.Null(MeteogramProfile.Read(hour, 11));
    }

    [Fact]
    public void RelativeHumidityFromSpecificHumidityAndHydrostaticPressure()
    {
        var p = MeteogramProfile.Read(Hour(Profiles()), 10)!;
        // level 1: 100 m above the ground at 980 hPa → ~968.5 hPa; e = 6 g/kg → 9.32 hPa; es(15 °C) = 17.04 hPa → 54.7 %
        Assert.InRange(p[0].Rh, 53.5f, 56f);
        // 1 km higher and 6.5 K colder the same vapour content is much closer to saturation
        Assert.True(p[1].Rh > p[0].Rh + 15);
        // supersaturated values are clipped
        var wet = MeteogramProfile.Read(Hour(Profiles(qvFactor: 3)), 10)!;
        Assert.Equal(100, wet[0].Rh);
    }

    [Fact]
    public void GapCellsAreTakenFromTheOtherModel()
    {
        var d2 = Hour(Profiles());
        var eu = Hour(Profiles(tOffset: 5));
        var gap = new bool[50];
        gap[42] = true;
        MeteogramProfile.FillGaps(d2, eu, gap);
        Assert.Equal(15, MeteogramProfile.Read(d2, 10)![0].T, 2);
        Assert.Equal(20, MeteogramProfile.Read(d2, 42)![0].T, 2);
    }
}
