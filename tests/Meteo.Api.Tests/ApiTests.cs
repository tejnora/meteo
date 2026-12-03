using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Meteo.Api.Cqrs;
using Meteo.Api.Forecast;
using Meteo.Core.Vector;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Meteo.Api.Tests;

public class LayerCatalogTests
{
    [Theory]
    [InlineData("FlightPlan", LayerType.FlightPlan, 0)]
    [InlineData("Wind-1500", LayerType.Wind, 1500)]
    [InlineData("Wind-0", LayerType.Wind, 0)]
    [InlineData("Slope-450", LayerType.Slope, 450)]
    [InlineData("Slope-800", LayerType.Slope, 800)]
    public void ParsesIds(string id, LayerType type, int height)
    {
        Assert.True(LayerCatalog.TryParse(id, out var k));
        Assert.Equal(new LayerKind(type, height), k);
        Assert.Equal(id, LayerCatalog.Id(k));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Nope")]
    [InlineData("42")]
    [InlineData("FlightPlan-3")]
    [InlineData("Wind-abc")]
    [InlineData("flightplan")]
    [InlineData("Slope")]
    [InlineData("Slope-455")]
    [InlineData("Slope-xyz")]
    public void RejectsInvalidIds(string? id) => Assert.False(LayerCatalog.TryParse(id, out _));
}

public class DispatcherTests
{
    private sealed record Echo(int Value) : IQuery<int>;
    private sealed class EchoHandler : IQueryHandler<Echo, int>
    {
        public Task<int> HandleAsync(Echo query, CancellationToken ct) => Task.FromResult(query.Value * 2);
    }

    private sealed record Bump : ICommand;
    private sealed class BumpHandler(Counter counter) : ICommandHandler<Bump>
    {
        public Task HandleAsync(Bump command, CancellationToken ct) { counter.Value++; return Task.CompletedTask; }
    }
    private sealed class Counter { public int Value; }

    [Fact]
    public async Task RoutesQueriesAndCommandsToHandlers()
    {
        var services = new ServiceCollection().AddSingleton<Counter>().AddCqrs(typeof(DispatcherTests).Assembly);
        await using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var d = scope.ServiceProvider.GetRequiredService<IDispatcher>();

        Assert.Equal(42, await d.QueryAsync(new Echo(21)));
        await d.SendAsync(new Bump());
        await d.SendAsync(new Bump());
        Assert.Equal(2, sp.GetRequiredService<Counter>().Value);
    }
}

/// <summary>The API over an empty database, with the automatic update switched off (no DWD download).</summary>
public class EndpointTests : IClassFixture<EndpointTests.Factory>
{
    public sealed class Factory : WebApplicationFactory<Program>
    {
        public string DbDir { get; } = Directory.CreateTempSubdirectory("meteo-api-test").FullName;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Forecast:AutoUpdate", "false");
            builder.UseSetting("Storage:DataDirectory", DbDir);
            builder.UseSetting("Storage:ImportLegacy", "false"); // never touch the developer's real data
            builder.UseSetting("Aerodromes:AutoImport", "false"); // no network in tests
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try { Directory.Delete(DbDir, true); } catch (IOException) { }
        }
    }

    private readonly HttpClient _client;
    public EndpointTests(Factory factory) => _client = factory.CreateClient();

    [Fact]
    public async Task ForecastInfoWithoutDataListsLayersAndBounds()
    {
        var json = await _client.GetFromJsonAsync<JsonElement>("/api/forecast");
        Assert.Equal(JsonValueKind.Null, json.GetProperty("createdUtc").ValueKind);
        Assert.Equal(0, json.GetProperty("days").GetArrayLength());
        var layers = json.GetProperty("layers").EnumerateArray().Select(l => l.GetProperty("id").GetString()).ToList();
        Assert.Contains("FlightPlan", layers);
        Assert.Contains("Wind-1500", layers);
        var b = json.GetProperty("bounds").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        Assert.InRange(b[0], 11, 13);   // west
        Assert.InRange(b[3], 50.5, 52); // north
    }

    [Fact]
    public async Task BaseMapHasReliefAndBorders()
    {
        var json = await _client.GetFromJsonAsync<JsonElement>("/api/basemap");
        Assert.True(json.GetProperty("relief").GetProperty("features").GetArrayLength() > 5);
        Assert.True(json.GetProperty("borders").GetProperty("features").GetArrayLength() > 0);
    }

    [Theory]
    [InlineData("/api/layers/Nope?day=2026-06-01&hour=12", HttpStatusCode.NotFound)]
    [InlineData("/api/layers/FlightPlan?day=1.6.2026&hour=12", HttpStatusCode.BadRequest)]
    [InlineData("/api/layers/FlightPlan?day=2026-06-01&hour=12", HttpStatusCode.NotFound)] // no forecast loaded
    public async Task LayerRequestsAreValidated(string url, HttpStatusCode expected) =>
        Assert.Equal(expected, (await _client.GetAsync(url)).StatusCode);

    [Fact]
    public async Task PointOutsideGridHasNoText()
    {
        var json = await _client.GetFromJsonAsync<JsonElement>("/api/point?layer=FlightPlan&day=2026-06-01&hour=12&lat=40&lon=0");
        Assert.Equal(JsonValueKind.Null, json.GetProperty("text").ValueKind);
    }

    [Fact]
    public async Task AerodromesAreRevalidatedWithETag()
    {
        var first = await _client.GetAsync("/api/aerodromes");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("no-cache", first.Headers.CacheControl!.ToString());
        var etag = first.Headers.ETag!;
        var again = new HttpRequestMessage(HttpMethod.Get, "/api/aerodromes");
        again.Headers.IfNoneMatch.Add(etag);
        Assert.Equal(HttpStatusCode.NotModified, (await _client.SendAsync(again)).StatusCode);
    }

    [Fact]
    public async Task UnknownApiPathIsNotFound() =>
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/forecast/update")).StatusCode);
}
