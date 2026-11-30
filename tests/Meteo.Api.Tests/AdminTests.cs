using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Meteo.Api.Admin;
using Meteo.Api.Storage;

namespace Meteo.Api.Tests;

public class UpdateScheduleTests
{
    private static readonly TimeZoneInfo Prague = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague");
    private static readonly TimeOnly[] Times = [new(4, 30), new(13, 30)];

    [Fact]
    public void NextAndPreviousRunInLocalTime()
    {
        var now = new DateTime(2026, 7, 1, 10, 0, 0, DateTimeKind.Utc); // 12:00 CEST
        Assert.Equal(new DateTime(2026, 7, 1, 11, 30, 0, DateTimeKind.Utc), UpdateSchedule.NextRunUtc(Times, now, Prague));
        Assert.Equal(new DateTime(2026, 7, 1, 2, 30, 0, DateTimeKind.Utc), UpdateSchedule.PreviousRunUtc(Times, now, Prague));
    }

    [Fact]
    public void NextRunRollsOverToTomorrowAndFollowsWinterTime()
    {
        var now = new DateTime(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc); // 21:00 CET
        Assert.Equal(new DateTime(2026, 12, 2, 3, 30, 0, DateTimeKind.Utc), UpdateSchedule.NextRunUtc(Times, now, Prague));
    }

    [Fact]
    public void EmptyScheduleHasNoRuns() => Assert.Null(UpdateSchedule.NextRunUtc([], DateTime.UtcNow, Prague));
}

public class AdminStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("meteo-admin-store").FullName;
    private MeteoDb _db;

    public AdminStoreTests() => _db = new MeteoDb(_dir);

    private AdminStore NewStore() => new(_db);

    /// <summary>Closes and reopens the database – what a server restart does.</summary>
    private void Reopen()
    {
        _db.Dispose();
        _db = new MeteoDb(_dir);
    }

    public void Dispose()
    {
        _db.Dispose();
        Directory.Delete(_dir, true);
    }

    [Fact]
    public void SeedsDefaultAdminAndPersists()
    {
        var store = NewStore();
        Assert.NotNull(store.VerifyLogin("admin", "pass"));
        Assert.True(store.FindUser("ADMIN")!.IsDefaultPassword); // names are case-insensitive
        Assert.Null(store.VerifyLogin("admin", "wrong"));
        Assert.Null(store.VerifyLogin("nobody", "pass"));

        store.AddUser("pilot", "dlouheheslo");
        store.SetSchedule(["06:00", "6:00", "12:30"]);
        Reopen();
        var reloaded = NewStore();
        Assert.NotNull(reloaded.VerifyLogin("pilot", "dlouheheslo"));
        Assert.Equal([new TimeOnly(6, 0), new TimeOnly(12, 30)], reloaded.Schedule);
    }

    [Fact]
    public void PasswordChangeRotatesStampAndClearsDefaultFlag()
    {
        var store = NewStore();
        var before = store.FindUser("admin")!.SecurityStamp;
        var user = store.UpdateUser("admin", null, "noveheslo1");
        Assert.NotEqual(before, user.SecurityStamp);
        Assert.False(user.IsDefaultPassword);
        Assert.Null(store.VerifyLogin("admin", "pass"));
    }

    [Theory]
    [InlineData("x", "dlouheheslo")]        // name too short
    [InlineData("pilot!", "dlouheheslo")]   // invalid character
    [InlineData("pilot", "kratke")]         // password too short
    [InlineData("Admin", "dlouheheslo")]    // exists (case-insensitive)
    public void RejectsInvalidUsers(string name, string password) =>
        Assert.Throws<AdminException>(() => NewStore().AddUser(name, password));

    [Fact]
    public void CannotDeleteSelfOrLastUser()
    {
        var store = NewStore();
        Assert.Throws<AdminException>(() => store.DeleteUser("admin", "admin"));
        Assert.Throws<AdminException>(() => store.DeleteUser("admin", "someone-else"));
        store.AddUser("pilot", "dlouheheslo");
        store.DeleteUser("pilot", "admin");
        Assert.Null(store.FindUser("pilot"));
    }

    [Fact]
    public void ScheduleChangeWakesWaiters()
    {
        var store = NewStore();
        var token = store.ScheduleChanged;
        store.SetSchedule(["05:00"]);
        Assert.True(token.IsCancellationRequested);
        Assert.Throws<AdminException>(() => store.SetSchedule(["25:00"]));
    }
}

public class AdminEndpointTests : IClassFixture<EndpointTests.Factory>
{
    private readonly EndpointTests.Factory _factory;
    public AdminEndpointTests(EndpointTests.Factory factory) => _factory = factory;

    private HttpClient Client() => _factory.CreateClient(); // own cookie container per client

    private static async Task<HttpResponseMessage> Login(HttpClient c, string user, string password) =>
        await c.PostAsJsonAsync("/api/admin/login", new { username = user, password });

    [Fact]
    public async Task AdminApiRequiresLogin()
    {
        var c = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/admin/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/api/admin/update", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(c, "admin", "wrong")).StatusCode);
    }

    [Fact]
    public async Task UserManagementAndSessionInvalidation()
    {
        var admin = Client();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, "admin", "pass")).StatusCode);

        var status = await admin.GetFromJsonAsync<JsonElement>("/api/admin/status");
        Assert.False(status.GetProperty("autoUpdateEnabled").GetBoolean());
        Assert.True(status.GetProperty("schedule").GetArrayLength() > 0);

        var name = "pilot" + Guid.NewGuid().ToString("N")[..6];
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/admin/users", new { username = name, password = "dlouheheslo" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/admin/users", new { username = name, password = "dlouheheslo" })).StatusCode);
        var tooShort = await admin.PostAsJsonAsync("/api/admin/users", new { username = name + "x", password = "abc" });
        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        Assert.Contains("8 znaků", await tooShort.Content.ReadAsStringAsync());

        // the new user logs in; the admin then changes their password → their session ends
        var pilot = Client();
        Assert.Equal(HttpStatusCode.OK, (await Login(pilot, name, "dlouheheslo")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await pilot.GetAsync("/api/admin/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/admin/users/{name}", new { newPassword = "jineheslo99" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await pilot.GetAsync("/api/admin/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(pilot, name, "jineheslo99")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/users/{name}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await pilot.GetAsync("/api/admin/me")).StatusCode);
    }

    [Fact]
    public async Task ScheduleIsValidated()
    {
        var c = Client();
        await Login(c, "admin", "pass");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PutAsJsonAsync("/api/admin/schedule", new { times = new[] { "7:61" } })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("/api/admin/schedule", new { times = new[] { "07:30", "16:30" } })).StatusCode);
        var status = await c.GetFromJsonAsync<JsonElement>("/api/admin/status");
        Assert.Equal(["07:30", "16:30"], status.GetProperty("schedule").EnumerateArray().Select(x => x.GetString()));
    }
}
