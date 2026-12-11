using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Meteo.Api.Turnpoints;
using Xunit;

namespace Meteo.Api.Tests;

public class TurnpointTests
{
    [Fact]
    public void ReadsCupWaypoints()
    {
        var r = TurnpointService.Parse("""
            name,code,country,lat,lon,elev,style,rwdir,rwlen,freq,desc
            "Podhořany","PODH",CZ,4956.400N,01531.600E,500.0m,5,,,,
            "Ronov, hrad","RON",CZ,4954.740N,01534.030E,1640ft,1,,,,"zřícenina"
            "Špatný",X,CZ,49.9N,15.5E,0m,1
            -----Related Tasks-----
            "Úloha","Podhořany","Ronov, hrad"
            """);
        Assert.Equal(["Podhořany", "Ronov, hrad"], r.Points.Select(p => p.Name));
        Assert.Equal(49 + 56.4 / 60, r.Points[0].Lat, 6);
        Assert.Equal(15 + 31.6 / 60, r.Points[0].Lon, 6);
        Assert.Equal(500, r.Points[0].ElevationM);
        Assert.Equal(500, r.Points[1].ElevationM); // 1640 ft
        Assert.Single(r.Warnings);
    }

    [Theory]
    [InlineData("4956.400N", true, 49.94)]
    [InlineData("4956.400S", true, -49.94)]
    [InlineData("01531.600E", false, 15.526667)]
    [InlineData("01531.600W", false, -15.526667)]
    public void CupCoordinates(string text, bool latitude, double expected) =>
        Assert.Equal(expected, TurnpointService.CupCoordinate(text, latitude)!.Value, 5);

    [Theory]
    [InlineData("4956.400E", true)]
    [InlineData("01531.600N", false)]
    [InlineData("4975.000N", true)]
    [InlineData("49.94", true)]
    public void RejectsBadCoordinates(string text, bool latitude) => Assert.Null(TurnpointService.CupCoordinate(text, latitude));
}

public class TurnpointEndpointTests : IClassFixture<EndpointTests.Factory>
{
    private readonly EndpointTests.Factory _factory;
    public TurnpointEndpointTests(EndpointTests.Factory factory) => _factory = factory;

    [Fact]
    public async Task SlopeAndMapFilesAreIndependent()
    {
        var c = _factory.CreateClient();
        await c.PostAsJsonAsync("/api/admin/login", new { username = "admin", password = "pass" });
        var slope = "\"Podhořany\",\"PODH\",CZ,4956.400N,01531.600E,500.0m,5\n"u8.ToArray();
        var map = "\"Kutná Hora\",\"KH\",CZ,4956.900N,01516.100E,250.0m,1\n\"Chotěboř\",\"CHO\",CZ,4943.200N,01540.300E,520.0m,1\n"u8.ToArray();
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/admin/turnpoints?name=svah.cup", new ByteArrayContent(slope))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/admin/mappoints?name=mapa.cup", new ByteArrayContent(map))).StatusCode);

        async Task<string[]> Names(string path)
        {
            var fc = await c.GetFromJsonAsync<JsonElement>(path);
            return fc.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("properties").GetProperty("name").GetString()!).ToArray();
        }
        Assert.Equal(["Podhořany"], await Names("/api/turnpoints"));
        Assert.Equal(["Kutná Hora", "Chotěboř"], await Names("/api/mappoints"));
        var status = await c.GetFromJsonAsync<JsonElement>("/api/admin/status");
        Assert.Equal("mapa.cup", status.GetProperty("mapPoints").GetProperty("fileName").GetString());
        Assert.Equal("svah.cup", status.GetProperty("turnpoints").GetProperty("fileName").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync("/api/admin/mappoints")).StatusCode);
        Assert.Empty(await Names("/api/mappoints"));
        Assert.Equal(["Podhořany"], await Names("/api/turnpoints"));
        await c.DeleteAsync("/api/admin/turnpoints");
    }
}
