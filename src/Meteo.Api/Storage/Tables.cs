using BTDB.FieldHandler;
using BTDB.ODBLayer;

namespace Meteo.Api.Storage;

// Relations (tables) of the server database. Renaming a class or property changes the stored schema – the persisted
// names keep the tables stable; BTDB upgrades rows to new properties automatically on read.

public class UserRow
{
    /// <summary>Lower-case user name (names are case-insensitive).</summary>
    [PrimaryKey(1)] public string Key { get; set; } = "";
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime? LastLoginUtc { get; set; }
    public bool IsDefaultPassword { get; set; }
    public string SecurityStamp { get; set; } = "";
}

[PersistedName("Users")]
public interface IUserTable : IRelation<UserRow>
{
    void Insert(UserRow row);
    void Update(UserRow row);
    UserRow? FindByIdOrDefault(string key);
    bool RemoveById(string key);
    IEnumerable<UserRow> ListById();
}

/// <summary>Small named values (update schedule, forecast index, migration marker).</summary>
public class SettingRow
{
    [PrimaryKey(1)] public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

[PersistedName("Settings")]
public interface ISettingTable : IRelation<SettingRow>
{
    SettingRow? FindByIdOrDefault(string key);
    bool RemoveById(string key);
}

public class UpdateHistoryRow
{
    /// <summary>Start time in ticks (UTC) – also the chronological order.</summary>
    [PrimaryKey(1)] public ulong Id { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string Trigger { get; set; } = "";
    public string? Models { get; set; }
}

[PersistedName("UpdateHistory")]
public interface IUpdateHistoryTable : IRelation<UpdateHistoryRow>
{
    bool Insert(UpdateHistoryRow row);
    bool RemoveById(ulong id);
    IEnumerable<UpdateHistoryRow> ListById();
}

/// <summary>One valid hour of the current forecast; the fields in the binary format of <see cref="Meteo.Core.Storage.FieldSerializer"/>.</summary>
public class ForecastHourRow
{
    [PrimaryKey(1)] public DateTime ValidUtc { get; set; }
    public string Model { get; set; } = "";
    public DateTime RunUtc { get; set; }
    public byte[] Fields { get; set; } = [];
}

[PersistedName("ForecastHours")]
public interface IForecastHourTable : IRelation<ForecastHourRow>
{
    void Insert(ForecastHourRow row);
    bool RemoveById(DateTime validUtc);
    IEnumerable<ForecastHourRow> ListById();
}

/// <summary>Time-invariant model fields (resampled level heights) by key.</summary>
public class StaticFieldsRow
{
    [PrimaryKey(1)] public string Key { get; set; } = "";
    public byte[] Fields { get; set; } = [];
}

[PersistedName("StaticFields")]
public interface IStaticFieldsTable : IRelation<StaticFieldsRow>
{
    StaticFieldsRow? FindByIdOrDefault(string key);
}

/// <summary>ASP.NET Data Protection key (encrypts the login cookies) as XML.</summary>
public class DataProtectionKeyRow
{
    [PrimaryKey(1)] public string Name { get; set; } = "";
    public string Xml { get; set; } = "";
}

[PersistedName("DataProtectionKeys")]
public interface IDataProtectionKeyTable : IRelation<DataProtectionKeyRow>
{
    IEnumerable<DataProtectionKeyRow> ListById();
}

/// <summary>Aerodrome from the Czech AIP (AD 1.3 + VFR Manual / AD 2); runways and frequencies as JSON.</summary>
public class AerodromeRow
{
    [PrimaryKey(1)] public string Icao { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>intl / public / private / mil</summary>
    public string Category { get; set; } = "";
    public string? Status { get; set; }
    public string Traffic { get; set; } = "";
    public string Rules { get; set; } = "";
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double? ElevationM { get; set; }
    public string RunwaysJson { get; set; } = "[]";
    public string FrequenciesJson { get; set; } = "[]";
    public string SourceUrl { get; set; } = "";
}

[PersistedName("Aerodromes")]
public interface IAerodromeTable : IRelation<AerodromeRow>
{
    void Insert(AerodromeRow row);
    bool RemoveById(string icao);
    IEnumerable<AerodromeRow> ListById();
}
