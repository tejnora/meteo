using System.Text.RegularExpressions;
using Meteo.Api.Storage;

namespace Meteo.Api.Admin;

/// <summary>A domain error of the administration (invalid input, conflict…) – returned to the client as a problem response.</summary>
public sealed class AdminException(string message, int statusCode = StatusCodes.Status400BadRequest) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class StoredUser
{
    public required string Username { get; set; }
    public required string PasswordHash { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? LastLoginUtc { get; set; }
    /// <summary>Still the initial password admin/pass – the admin page shows a warning.</summary>
    public bool IsDefaultPassword { get; set; }
    /// <summary>Changes with the name or password; sessions with another stamp are rejected (logs out other sessions).</summary>
    public string SecurityStamp { get; set; } = NewStamp();

    internal static string NewStamp() => Guid.NewGuid().ToString("N");
}

/// <summary>One forecast update run.</summary>
public sealed record UpdateRecord(DateTime StartUtc, DateTime EndUtc, bool Ok, string? Error, string Trigger, string? Models)
{
    public double DurationSeconds => (EndUtc - StartUtc).TotalSeconds;
}

/// <summary>
/// Users, update schedule and update history of the administration, stored in the server database (<see cref="MeteoDb"/>).
/// Every change is one BTDB transaction; reads work on consistent snapshots.
/// </summary>
public sealed partial class AdminStore
{
    public const string DefaultUser = "admin";
    public const string DefaultPassword = "pass";
    public const int MinPasswordLength = 8;
    /// <summary>Update runs kept in the history (older ones are deleted with the next run).</summary>
    private const int MaxHistory = 10;
    internal const string ScheduleKey = "admin.schedule";

    /// <summary>ICON-D2 runs every 3 h and is complete about 1.5 h later.</summary>
    public static readonly IReadOnlyList<string> DefaultSchedule = ["04:30", "07:30", "10:30", "13:30", "16:30", "19:30"];

    private readonly MeteoDb _db;
    private readonly Lock _scheduleLock = new();
    private CancellationTokenSource _scheduleChanged = new();

    public AdminStore(MeteoDb db)
    {
        _db = db;
        // first start: the initial administrator admin/pass (the page asks to change it)
        _db.Write(tr =>
        {
            var users = tr.GetRelation<IUserTable>();
            if (users.ListById().Any()) return;
            users.Insert(ToRow(new StoredUser
            {
                Username = DefaultUser, PasswordHash = PasswordHasher.Hash(DefaultPassword), CreatedUtc = DateTime.UtcNow, IsDefaultPassword = true,
            }));
        });
    }

    // ---- users ------------------------------------------------------------------------------------------

    public IReadOnlyList<StoredUser> Users => _db.Read(tr => tr.GetRelation<IUserTable>().ListById().Select(FromRow).ToList());

    public StoredUser? FindUser(string username) =>
        _db.Read(tr => tr.GetRelation<IUserTable>().FindByIdOrDefault(Key(username)) is { } r ? FromRow(r) : null);

    public StoredUser? VerifyLogin(string username, string password)
    {
        var user = FindUser(username);
        if (user is null)
        {
            PasswordHasher.DummyVerify(password);
            return null;
        }
        if (!PasswordHasher.Verify(password, user.PasswordHash)) return null;
        return _db.Write(tr =>
        {
            var users = tr.GetRelation<IUserTable>();
            if (users.FindByIdOrDefault(Key(username)) is not { } row) return null;
            row.LastLoginUtc = DateTime.UtcNow;
            users.Update(row);
            return FromRow(row);
        });
    }

    public StoredUser AddUser(string username, string password)
    {
        username = ValidUsername(username);
        ValidPassword(password);
        var hash = PasswordHasher.Hash(password); // slow – outside the transaction
        return _db.Write(tr =>
        {
            var users = tr.GetRelation<IUserTable>();
            if (users.FindByIdOrDefault(Key(username)) != null)
                throw new AdminException($"Uživatel „{username}“ už existuje.", StatusCodes.Status409Conflict);
            var user = new StoredUser { Username = username, PasswordHash = hash, CreatedUtc = DateTime.UtcNow };
            users.Insert(ToRow(user));
            return user;
        });
    }

    /// <summary>Renames the user and/or sets a new password (null = unchanged). Either change logs out the user's other sessions.</summary>
    public StoredUser UpdateUser(string username, string? newUsername, string? newPassword)
    {
        if (newUsername != null) newUsername = ValidUsername(newUsername);
        if (newPassword != null) ValidPassword(newPassword);
        var hash = newPassword is null ? null : PasswordHasher.Hash(newPassword);
        return _db.Write(tr =>
        {
            var users = tr.GetRelation<IUserTable>();
            var row = users.FindByIdOrDefault(Key(username))
                      ?? throw new AdminException($"Uživatel „{username}“ neexistuje.", StatusCodes.Status404NotFound);
            var user = FromRow(row);
            bool rename = newUsername != null && newUsername != user.Username;
            if (rename && Key(newUsername!) != row.Key && users.FindByIdOrDefault(Key(newUsername!)) != null)
                throw new AdminException($"Uživatel „{newUsername}“ už existuje.", StatusCodes.Status409Conflict);
            if (rename) user.Username = newUsername!;
            if (hash != null)
            {
                user.PasswordHash = hash;
                user.IsDefaultPassword = false;
            }
            if (rename || hash != null) user.SecurityStamp = StoredUser.NewStamp();
            // the (lower-case) name is the primary key: a rename is remove + insert in the same transaction
            users.RemoveById(row.Key);
            users.Insert(ToRow(user));
            return user;
        });
    }

    public void DeleteUser(string username, string currentUser)
    {
        if (Key(username) == Key(currentUser)) throw new AdminException("Nemůžete smazat sami sebe.");
        _db.Write(tr =>
        {
            var users = tr.GetRelation<IUserTable>();
            if (users.FindByIdOrDefault(Key(username)) is null)
                throw new AdminException($"Uživatel „{username}“ neexistuje.", StatusCodes.Status404NotFound);
            if (users.ListById().Count() == 1) throw new AdminException("Poslední uživatel nejde smazat.");
            users.RemoveById(Key(username));
        });
    }

    private static string Key(string username) => username.Trim().ToLowerInvariant();

    private static string ValidUsername(string username)
    {
        username = username.Trim();
        if (!UsernamePattern().IsMatch(username))
            throw new AdminException("Jméno musí mít 2–32 znaků: písmena bez diakritiky, číslice, tečka, pomlčka nebo podtržítko.");
        return username;
    }

    private static void ValidPassword(string password)
    {
        if (password.Length < MinPasswordLength) throw new AdminException($"Heslo musí mít alespoň {MinPasswordLength} znaků.");
        if (password.Length > 200) throw new AdminException("Heslo je příliš dlouhé.");
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{2,32}$")]
    private static partial Regex UsernamePattern();

    internal static UserRow ToRow(StoredUser u) => new()
    {
        Key = Key(u.Username), Username = u.Username, PasswordHash = u.PasswordHash, CreatedUtc = u.CreatedUtc,
        LastLoginUtc = u.LastLoginUtc, IsDefaultPassword = u.IsDefaultPassword, SecurityStamp = u.SecurityStamp,
    };

    private static StoredUser FromRow(UserRow r) => new()
    {
        Username = r.Username, PasswordHash = r.PasswordHash, CreatedUtc = Utc(r.CreatedUtc),
        LastLoginUtc = r.LastLoginUtc is { } l ? Utc(l) : null, IsDefaultPassword = r.IsDefaultPassword, SecurityStamp = r.SecurityStamp,
    };

    private static DateTime Utc(DateTime t) => DateTime.SpecifyKind(t, DateTimeKind.Utc);

    // ---- update schedule ---------------------------------------------------------------------------------

    /// <summary>Local times (HH:mm, Europe/Prague) of the automatic forecast update; empty = manual only.</summary>
    public IReadOnlyList<TimeOnly> Schedule => _db.Read(tr =>
    {
        var stored = MeteoDb.GetSetting(tr, ScheduleKey);
        var times = stored is null ? DefaultSchedule : stored.Split(',', StringSplitOptions.RemoveEmptyEntries);
        return times.Select(UpdateSchedule.Parse).Order().ToList();
    });

    /// <summary>Cancelled when the schedule changes – the update worker waits on it to re-plan.</summary>
    public CancellationToken ScheduleChanged
    {
        get { lock (_scheduleLock) return _scheduleChanged.Token; }
    }

    public void SetSchedule(IEnumerable<string> times)
    {
        var parsed = times.Select(t => UpdateSchedule.TryParse(t, out var x) ? x : throw new AdminException($"Neplatný čas „{t}“ (očekáváno HH:mm)."))
            .Distinct().Order().ToList();
        if (parsed.Count > 48) throw new AdminException("Nejvýše 48 časů denně.");
        _db.Write(tr => MeteoDb.SetSetting(tr, ScheduleKey, string.Join(',', parsed.Select(t => t.ToString("HH:mm")))));
        CancellationTokenSource old;
        lock (_scheduleLock)
        {
            old = _scheduleChanged;
            _scheduleChanged = new CancellationTokenSource();
        }
        old.Cancel();
        old.Dispose();
    }

    // ---- update history ----------------------------------------------------------------------------------

    /// <summary>Newest first.</summary>
    public IReadOnlyList<UpdateRecord> History => _db.Read(tr =>
        tr.GetRelation<IUpdateHistoryTable>().ListById().Reverse().Take(MaxHistory) // older rows go with the next run
            .Select(r => new UpdateRecord(Utc(r.StartUtc), Utc(r.EndUtc), r.Ok, r.Error, r.Trigger, r.Models)).ToList());

    public void AddHistory(UpdateRecord record) => _db.Write(tr => AddHistory(tr, record));

    /// <summary>Inserts a history row and keeps the newest <see cref="MaxHistory"/> (also used by the legacy import).</summary>
    internal static void AddHistory(BTDB.ODBLayer.IObjectDBTransaction tr, UpdateRecord record)
    {
        var history = tr.GetRelation<IUpdateHistoryTable>();
        var id = (ulong)record.StartUtc.Ticks;
        while (!history.Insert(new UpdateHistoryRow
               {
                   Id = id, StartUtc = record.StartUtc, EndUtc = record.EndUtc, Ok = record.Ok, Error = record.Error,
                   Trigger = record.Trigger, Models = record.Models,
               }))
            id++; // two runs started in the same tick
        var all = history.ListById().Select(r => r.Id).ToList();
        foreach (var old in all.Take(Math.Max(0, all.Count - MaxHistory))) history.RemoveById(old);
    }
}
