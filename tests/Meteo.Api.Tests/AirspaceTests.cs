using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Meteo.Api.Airspaces;

namespace Meteo.Api.Tests;

public class OpenAirParserTests
{
    private const string Sample = """
        ******** EFFECTIVE 01APR26 ********
        *Setting colour of Danger (Q) airspace
        AC Q
        SP 0,2,127,0,127
        SB -1,-1,-1

        AC Q
        AN DROPZONE Test 119.655
        AF 119.655
        AG Test RADIO
        AH FL 95
        AL 0 AGL
        V X=50:00:00 N 015:00:00 E
        DC 2 *NM

        AC C
        AN TMA TEST
        AH 3500 MSL
        AL 2500 MSL
        DP 50:00:00 N 014:00:00 E
        V X=50:00:00 N 014:30:00 E *center
        V D=+
        DB 50:00:00 N 014:00:00 E, 50:00:00 N 015:00:00 E
        DP 49:50:00 N 014:30:00 E

        AC D
        AY CTR
        AN CTR WITHOUT SHAPE
        AH 3500 MSL
        AL GND
        """;

    [Fact]
    public void ParsesCircleArcStylesAndLimits()
    {
        var r = OpenAirParser.Parse(Sample);
        Assert.Equal("01APR26", r.Effective);
        Assert.Equal(2, r.Airspaces.Count);
        Assert.Single(r.Warnings); // the CTR without points

        var dz = r.Airspaces[0];
        Assert.Equal("výsadky", dz.Category);
        Assert.Equal("#7F007F", dz.Color); // colour of the class from the style record
        Assert.Equal("GND", dz.Lower.Text);
        Assert.Equal(9500 * 0.3048, dz.Upper.Meters, 1);
        Assert.Equal("119.655", dz.Frequency);
        // circle of 2 NM: every point 3704 m from the centre
        foreach (var (lat, lon) in dz.Ring)
        {
            double dy = (lat - 50) * 111195, dx = (lon - 15) * 111195 * Math.Cos(50 * Math.PI / 180);
            Assert.InRange(Math.Sqrt(dx * dx + dy * dy), 3690, 3720);
        }
        Assert.Equal(dz.Ring[0], dz.Ring[^1]);

        // clockwise arc from west to east of the centre passes north of it
        var tma = r.Airspaces[1];
        Assert.Equal("TMA", tma.Category);
        Assert.Equal(2500 * 0.3048, tma.Lower.Meters, 1);
        Assert.True(tma.Ring.Max(p => p.Lat) > 50.2);
        Assert.Contains((50.0, 15.0), tma.Ring); // the arc ends exactly at its end point
    }

    [Theory]
    [InlineData("FL 95", "FL 95", 2895.6)]
    [InlineData("FL95", "FL 95", 2895.6)]
    [InlineData("4000 MSL", "4000 ft MSL", 1219.2)]
    [InlineData("4000ft AMSL", "4000 ft MSL", 1219.2)]
    [InlineData("1000 AGL", "1000 ft AGL", 304.8)]
    [InlineData("1500m MSL", "1500 m MSL", 1500)]
    [InlineData("GND", "GND", 0)]
    [InlineData("SFC", "GND", 0)]
    public void ParsesLimits(string text, string shown, double meters)
    {
        var l = OpenAirParser.ParseLimit(text);
        Assert.Equal(shown, l.Text);
        Assert.Equal(meters, l.Meters, 1);
    }

    [Fact]
    public void ParsesCoordinateForms()
    {
        Assert.Equal((50.1, 14.25), OpenAirParser.ParseCoord("50:06:00 N 014:15:00 E"));
        var (lat, lon) = OpenAirParser.ParseCoord("50:06.5N 14:15.5W");
        Assert.Equal(50.10833, lat, 4);
        Assert.Equal(-14.25833, lon, 4);
    }
}

public class AirspaceEndpointTests : IClassFixture<EndpointTests.Factory>
{
    private readonly EndpointTests.Factory _factory;
    public AirspaceEndpointTests(EndpointTests.Factory factory) => _factory = factory;

    private const string File = """
        AC P
        AN LKP99 TEST
        AH 4000 MSL
        AL GND
        DP 50:00:00 N 014:00:00 E
        DP 50:10:00 N 014:00:00 E
        DP 50:10:00 N 014:10:00 E

        AC C
        AN TMA HIGH
        AH FL 95
        AL FL 65
        DP 49:00:00 N 014:00:00 E
        DP 49:10:00 N 014:00:00 E
        DP 49:10:00 N 014:10:00 E
        """;

    [Fact]
    public async Task UploadFilterAndDelete()
    {
        var c = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await c.PostAsync("/api/admin/airspaces?name=a.txt", new ByteArrayContent(Encoding.UTF8.GetBytes(File)))).StatusCode);
        await c.PostAsJsonAsync("/api/admin/login", new { username = "admin", password = "pass" });

        var bad = await c.PostAsync("/api/admin/airspaces?name=x.txt", new ByteArrayContent("nic"u8.ToArray()));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var up = await c.PostAsync("/api/admin/airspaces?name=CZ.txt", new ByteArrayContent(Encoding.UTF8.GetBytes(File)));
        Assert.Equal(HttpStatusCode.OK, up.StatusCode);

        async Task<string[]> Names()
        {
            var fc = await c.GetFromJsonAsync<JsonElement>("/api/airspaces");
            return fc.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("properties").GetProperty("name").GetString()!).ToArray();
        }
        Assert.Equal(["TMA HIGH", "LKP99 TEST"], await Names()); // the higher one first (drawn below)

        // FL 65 ≈ 1981 m: hidden with a limit of 1500 m
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/admin/airspaces/settings", new { maxHeightM = 1500 })).StatusCode);
        Assert.Equal(["LKP99 TEST"], await Names());
        var status = await c.GetFromJsonAsync<JsonElement>("/api/admin/status");
        var a = status.GetProperty("airspaces");
        Assert.Equal(2, a.GetProperty("count").GetInt32());
        Assert.Equal(1, a.GetProperty("shown").GetInt32());
        Assert.Equal("CZ.txt", a.GetProperty("fileName").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/admin/airspaces/settings", new { maxHeightM = -5 })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/admin/airspaces/settings", new { maxHeightM = (double?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync("/api/admin/airspaces")).StatusCode);
        Assert.Empty(await Names());
    }
}
