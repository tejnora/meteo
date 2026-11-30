using System.Text.Json;
using Meteo.Api.Admin;
using Meteo.Core.Model;
using Meteo.Core.Storage;

namespace Meteo.Api.Storage;

/// <summary>
/// One-time import of the data the server kept in files before BTDB: the processed forecast of the file cache (shared
/// with the WPF viewer, %LOCALAPPDATA%\Meteo\cache) and admin.json (users, schedule, history). Runs once per database
/// (marker in the settings); the files are left untouched. <c>Storage:ImportLegacy = false</c> switches it off.
/// </summary>
internal static class LegacyImport
{
    private const string DoneKey = "legacy.imported";

    private sealed record LegacyAdmin(List<StoredUser>? Users, List<string>? Schedule, List<UpdateRecord>? History);

    public static void Run(MeteoDb db, IConfiguration config, ILogger log)
    {
        if (!config.GetValue("Storage:ImportLegacy", true)) return;
        if (db.Read(tr => MeteoDb.GetSetting(tr, DoneKey)) != null) return;

        var adminFile = config["Storage:LegacyAdminFile"] is { Length: > 0 } a ? a
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meteo", "admin", "admin.json");
        try
        {
            if (File.Exists(adminFile)) ImportAdmin(db, adminFile, log);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            log.LogWarning(ex, "Legacy admin data {File} not imported", adminFile);
        }

        var cacheDir = config["Storage:LegacyForecastDirectory"] is { Length: > 0 } c ? c : new ForecastOptions().CacheDirectory;
        try
        {
            if (Directory.Exists(Path.Combine(cacheDir, "forecast"))) ImportForecast(db, cacheDir, log);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            log.LogWarning(ex, "Legacy forecast cache {Dir} not imported", cacheDir);
        }

        db.Write(tr => MeteoDb.SetSetting(tr, DoneKey, DateTime.UtcNow.ToString("O")));
    }

    private static void ImportAdmin(MeteoDb db, string file, ILogger log)
    {
        var legacy = JsonSerializer.Deserialize<LegacyAdmin>(File.ReadAllText(file));
        if (legacy is null) return;
        db.Write(tr =>
        {
            var users = tr.GetRelation<IUserTable>();
            if (!users.ListById().Any())
                foreach (var u in legacy.Users ?? []) users.Insert(AdminStore.ToRow(u));
            if (legacy.Schedule is { } schedule) MeteoDb.SetSetting(tr, AdminStore.ScheduleKey, string.Join(',', schedule));
            foreach (var h in legacy.History ?? []) AdminStore.AddHistory(tr, h);
        });
        log.LogInformation("Imported {Users} users and {History} update records from {File}", legacy.Users?.Count ?? 0, legacy.History?.Count ?? 0, file);
    }

    private static void ImportForecast(MeteoDb db, string cacheDir, ILogger log)
    {
        var store = new BtdbForecastStore(db);
        var files = new ForecastStore(cacheDir);
        if (!store.HasForecast && files.Load() is { Hours.Count: > 0 } run)
        {
            store.Save(run);
            log.LogInformation("Imported forecast created {Created:u} ({Hours} hours) from {Dir}", run.CreatedUtc, run.Hours.Count, cacheDir);
        }
        var staticDir = Path.Combine(cacheDir, "static");
        foreach (var path in Directory.EnumerateFiles(staticDir, "*.bin"))
        {
            var key = Path.GetFileNameWithoutExtension(path);
            if (store.LoadStatic(key) is null && files.LoadStatic(key) is { } fields) store.SaveStatic(key, fields);
        }
    }
}
