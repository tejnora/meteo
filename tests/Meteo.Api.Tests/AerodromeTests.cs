using System.Text.Json;
using Meteo.Api.Aerodromes;

namespace Meteo.Api.Tests;

/// <summary>Parsers of the AIP pages on reduced copies of the real markup (aim.rlp.cz, AIRAC 26 NOV 26).</summary>
public class AipParserTests
{
    private const string IndexHtml = """
        <table><tr><th>Aerodrome / heliport name</th><th>Type</th></tr>
        <tr><td colspan="7"><p><strong id="ID_1">AERODROMES</strong></p></td></tr>
        <tr><td><p><strong><span class="SD">Benešov</span><span class="sdParams" style="display: none;">TAD_HP;Annotation:114881.cze;2675</span></strong></p></td>
            <td><p><strong><span class="SD">LKBE</span><span class="sdParams" style="display: none;">TAD_HP;CODE_ICAO;2675</span></strong></p></td>
            <td><p>INTL-NTL</p></td><td><p>VFR</p></td><td><p>1B</p></td><td><p>G</p></td><td><p>VFR manual</p></td></tr>
        <tr><td><p>BRNO/Tuřany</p></td><td><p>LKTB</p></td><td>INTL-NTL</td><td>IFR/VFR</td><td>4D (NLA)</td><td>S, NS, G</td>
            <td><p>AD2- <span class="SD">LKTB</span><span class="sdParams" style="display: none;">TAD_HP;CODE_ICAO;2685</span></p></td></tr>
        <tr><td colspan="7"><p><strong>HELIPORTS</strong></p></td></tr>
        <tr><td>Brno - Sv. Anna</td><td>LKBV</td><td>NTL</td><td>VFR</td><td>H1</td><td>HEMS</td><td>VFR manual</td></tr>
        </table>
        """;

    private const string VfrHtml = """
        <div class="aip">WEF<br>26 NOV 26 (1)</div>
        <div id="aerodrome-info"> <h2>LKBE - Benešov</h2>
        <div id="aerodrome-statut"><img src="ad/icons/statut.png" alt="Statut">Public domestic aerodrome / Private international aerodrome </div>
        <div id="aerodrome-provoz"><img src="ad/icons/provoz.png" alt="Provoz">VFR day/night </div>
        <div id="aerodrome-poloha"><strong>ARP:</strong> 49°&nbsp;44'&nbsp;27"&nbsp;N, 14°&nbsp;38'&nbsp;41"&nbsp;E<br>5,6 km SSW Benešov<br><strong>ELEV:</strong> 1322 ft / 403 m<br><strong>Circuit:</strong> 2460 ft / 750 m AMSL </div>
        <div id="aerodrome-sluzby"> <div>1 APR - 31 OCT 0800-1500</div> </div>
        <div id="aerodrome-frekvence"><img src="ad/icons/frekvence.png" alt="Frekvence"><div><span>Bene RADIO</span>118,005 </div> </div>
        <div id="aerodrome-postupy"><p>Customs O/R.</p></div>
        <table id="aerodrome-drahy"> <tr> <th>RWY</th> <th>Magnetic direction</th> <th>RWY dimensions</th> <th>Strength</th> </tr>
        <tr> <td><strong>06</strong></td> <td>060° </td> <td>720 x 23</td> <td>5700 kg / 0.7 MPa</td> </tr>
        <tr> <td><strong>24</strong></td> <td>240° </td> <td>720 x 23</td> <td>5700 kg / 0.7 MPa</td> </tr>
        <tr> <td><strong>09R</strong></td> <td>087° </td> <td>750 x 18</td> <td>5700 kg</td> </tr>
        <tr> <td><strong>27L</strong></td> <td>267° </td> <td>750 x 18</td> <td>5700 kg</td> </tr>
        </table></div>
        """;

    private const string Ad2Html = """
        <td>ARP coordinates and site at AD</td><td>495622.43N<span class="sdParams" style="display: none;">TAD_HP;GEO_LAT;2692</span>
        0152254.96E<span class="sdParams" style="display: none;">TAD_HP;GEO_LONG;2692</span> RWY centre</td>
        <td>Elevation / Reference temperature</td><td>793.5<span class="sdParams">TAD_HP;VAL_ELEV;2692</span> ft<span class="sdParams">TAD_HP;UOM_DIST_VER;2692</span>
        / 241,9<span class="sdParams">TAD_HP;VAL_ELEV;2692</span> m 24.7</td>
        """;

    [Fact]
    public void ParsesIndexAndSkipsAnnotations()
    {
        var index = AipParser.ParseIndex(IndexHtml);
        Assert.Equal(3, index.Count);
        Assert.Equal(new AipIndexEntry("LKBE", "Benešov", "INTL-NTL", "VFR", false, false), index[0]);
        Assert.True(index[1].InAd2);
        Assert.True(index[2].Heliport);
    }

    [Fact]
    public void ParsesVfrManualPage()
    {
        var d = AipParser.ParseVfrPage(VfrHtml)!;
        Assert.Equal("Public domestic aerodrome / Private international aerodrome", d.Status);
        Assert.Equal(49 + 44 / 60.0 + 27 / 3600.0, d.Lat, 6);
        Assert.Equal(14 + 38 / 60.0 + 41 / 3600.0, d.Lon, 6);
        Assert.Equal(403, d.ElevationM);
        Assert.Equal([new AipFrequency("Bene RADIO", "118,005")], d.Frequencies);
        Assert.Equal(4, d.Runways.Count);
        Assert.Equal(new AipRunway("09R", 87, 750, 18), d.Runways[2]);
        Assert.Equal("26 NOV 26", d.Wef);
    }

    [Fact]
    public void ParsesAd2Page()
    {
        var d = AipParser.ParseAd2Page(Ad2Html)!;
        Assert.Equal(49 + 56 / 60.0 + 22.43 / 3600, d.Lat, 6);
        Assert.Equal(15 + 22 / 60.0 + 54.96 / 3600, d.Lon, 6);
        Assert.Equal(241.9, d.ElevationM!.Value, 3);
    }

    [Fact]
    public void PageWithoutPositionIsRejected() => Assert.Null(AipParser.ParseVfrPage("<html><body>Not found</body></html>"));

    [Fact]
    public void PairsRunwayDirections()
    {
        var pairs = AerodromeHandlers.Pair(AipParser.ParseVfrPage(VfrHtml)!.Runways.ToList());
        Assert.Equal(["06/24", "09R/27L"], pairs.Select(r => r.Designation));
    }

    [Fact]
    public void GeoJsonHasTrueRunwayHeadingAndCategory()
    {
        var d = AipParser.ParseVfrPage(VfrHtml)!;
        var row = AerodromeImporter.ToRow(new AipIndexEntry("LKBE", "Benešov", "INTL-NTL", "VFR", false, false), d, "https://example/lkbe");
        Assert.Equal("public", row.Category);
        var json = JsonDocument.Parse(AerodromeHandlers.ToGeoJson([row])).RootElement.GetProperty("features")[0];
        var p = json.GetProperty("properties");
        Assert.Equal(87 + AerodromeImporter.MagneticVariation, p.GetProperty("heading").GetDouble(), 1); // the longer runway 09R/27L
        Assert.Equal("06/24 720×23, 09R/27L 750×18", p.GetProperty("runways").GetString());
        Assert.Equal("Bene RADIO 118,005", p.GetProperty("frequencies").GetString());
        Assert.Equal(14.64472, json.GetProperty("geometry").GetProperty("coordinates")[0].GetDouble(), 4);
    }
}
