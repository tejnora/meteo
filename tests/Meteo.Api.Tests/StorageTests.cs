using System.Text.Json;
using System.Xml.Linq;
using Meteo.Api.Admin;
using Meteo.Api.Storage;
using Meteo.Core.Geo;
using Meteo.Core.Model;
using Meteo.Core.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Meteo.Api.Tests;

public class StorageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("meteo-storage").FullName;
    private string DbDir => Path.Combine(_dir, "db");

    public void Dispose() => Directory.Delete(_dir, true);

    private static ForecastRun Run(DateTime created, params int[] hours)
    {
        var run = new ForecastRun { Grid = GridDefinition.CzechRepublic5Km, CreatedUtc = created, WindHeights = [500, 1500] };
        foreach (var h in hours)
            run.Hours.Add(new ForecastHour
            {
                ValidUtc = new DateTime(2026, 6, 1, h, 0, 0, DateTimeKind.Utc), Model = "ICON-D2",
                RunUtc = new DateTime(2026, 6, 1, 3, 0, 0, DateTimeKind.Utc),
                Fields = new() { ["t2m"] = [h, h + 0.5f, float.NaN], ["clcl"] = [1, 2] },
            });
        return run;
    }

    [Fact]
    public void ForecastRoundTripsAndNewRunReplacesOld()
    {
        using (var db = new MeteoDb(DbDir))
        {
            var store = new BtdbForecastStore(db);
            Assert.Null(store.Load());
            store.Save(Run(new DateTime(2026, 6, 1, 4, 0, 0, DateTimeKind.Utc), 10, 11, 12));
            store.Save(Run(new DateTime(2026, 6, 1, 7, 0, 0, DateTimeKind.Utc), 12, 13));
            store.SaveStatic("ICON-D2_hhl", new() { ["hhl"] = [100, 200] });
        }
        using (var db = new MeteoDb(DbDir)) // after a restart
        {
            var store = new BtdbForecastStore(db);
            var run = store.Load()!;
            Assert.Equal(new DateTime(2026, 6, 1, 7, 0, 0, DateTimeKind.Utc), run.CreatedUtc);
            Assert.Equal(GridDefinition.CzechRepublic5Km, run.Grid);
            Assert.Equal([12, 13], run.Hours.Select(h => h.ValidUtc.Hour));   // hours of the old run are gone
            Assert.Equal(DateTimeKind.Utc, run.Hours[0].ValidUtc.Kind);
            Assert.Equal([13f, 13.5f], run.Hours[1].Fields["t2m"].Take(2));
            Assert.True(float.IsNaN(run.Hours[1].Fields["t2m"][2]));
            Assert.Equal([100f, 200f], store.LoadStatic("ICON-D2_hhl")!["hhl"]);
            Assert.Null(store.LoadStatic("missing"));
        }
    }

    [Fact]
    public void SecondProcessCannotOpenTheSameDatabase()
    {
        using var db = new MeteoDb(DbDir);
        Assert.Throws<InvalidOperationException>(() => new MeteoDb(DbDir));
    }

    [Fact]
    public void DataProtectionKeysPersist()
    {
        using (var db = new MeteoDb(DbDir))
            new BtdbXmlRepository(db).StoreElement(new XElement("key", new XAttribute("id", "1")), "key-1");
        using (var db = new MeteoDb(DbDir))
            Assert.Equal("1", new BtdbXmlRepository(db).GetAllElements().Single().Attribute("id")!.Value);
    }

    [Fact]
    public void ImportsLegacyFilesOnce()
    {
        // legacy file cache and admin.json as the previous version wrote them
        var cacheDir = Path.Combine(_dir, "cache");
        new ForecastStore(cacheDir).Save(Run(new DateTime(2026, 5, 9, 4, 0, 0, DateTimeKind.Utc), 9, 10));
        new ForecastStore(cacheDir).SaveStatic("ICON-EU_hhl", new() { ["hhl"] = [1] });
        var adminFile = Path.Combine(_dir, "admin.json");
        File.WriteAllText(adminFile, JsonSerializer.Serialize(new
        {
            Users = new[] { new StoredUser { Username = "pilot", PasswordHash = PasswordHasher.Hash("dlouheheslo"), CreatedUtc = DateTime.UtcNow } },
            Schedule = new[] { "05:00", "11:00" },
            History = new[] { new UpdateRecord(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow, true, null, "plán", "ICON-D2") },
        }));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:LegacyForecastDirectory"] = cacheDir, ["Storage:LegacyAdminFile"] = adminFile,
        }).Build();

        using (var db = new MeteoDb(DbDir))
        {
            LegacyImport.Run(db, config, NullLogger.Instance);
            var admin = new AdminStore(db);
            Assert.Equal(["pilot"], admin.Users.Select(u => u.Username));           // imported – no default admin added
            Assert.NotNull(admin.VerifyLogin("pilot", "dlouheheslo"));
            Assert.Equal([new TimeOnly(5, 0), new TimeOnly(11, 0)], admin.Schedule);
            Assert.Single(admin.History);
            var store = new BtdbForecastStore(db);
            Assert.Equal(2, store.Load()!.Hours.Count);
            Assert.NotNull(store.LoadStatic("ICON-EU_hhl"));

            // a second start does not import again (e.g. after the user was deleted)
            admin.AddUser("druhy", "dlouheheslo");
            admin.DeleteUser("pilot", "druhy");
            LegacyImport.Run(db, config, NullLogger.Instance);
            Assert.Equal(["druhy"], admin.Users.Select(u => u.Username));
        }
    }
}
