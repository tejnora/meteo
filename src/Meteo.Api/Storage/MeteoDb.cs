using BTDB.KVDBLayer;
using BTDB.ODBLayer;

namespace Meteo.Api.Storage;

/// <summary>
/// The server's persistent data in one embedded BTDB database (key-value store + ObjectDB relations), directory
/// <c>Storage:DataDirectory</c> (default %LOCALAPPDATA%\Meteo\server\db). Transactions are ACID; readers run in
/// parallel, writers one at a time. The directory is locked so a second process cannot open the same database.
/// </summary>
public sealed class MeteoDb : IDisposable
{
    public static readonly Type[] Relations =
    [
        typeof(IUserTable), typeof(ISettingTable), typeof(IUpdateHistoryTable), typeof(IForecastHourTable),
        typeof(IStaticFieldsTable), typeof(IDataProtectionKeyTable), typeof(IAerodromeTable),
    ];

    private readonly FileStream _lock;
    private readonly OnDiskFileCollection _files;
    private readonly BTreeKeyValueDB _kv;
    private readonly ObjectDB _odb;

    public MeteoDb(string directory)
    {
        // {directory}/meteo.lock guards against a second process, {directory}/data holds only BTDB's own files
        var data = Path.Combine(directory, "data");
        Directory.CreateDirectory(data);
        DataDirectory = directory;
        try
        {
            _lock = new FileStream(Path.Combine(directory, "meteo.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException($"Databázi {directory} už používá jiný proces.", ex);
        }
        try
        {
            _files = new OnDiskFileCollection(data);
            _kv = new BTreeKeyValueDB(_files);
            _odb = new ObjectDB();
            _odb.Open(_kv, false, new DBOptions().WithoutAutoRegistrationOfRelations());
            _odb.InitializeRelations(Relations).AsTask().GetAwaiter().GetResult();
        }
        catch
        {
            _odb?.Dispose();
            _kv?.Dispose();
            _files?.Dispose();
            _lock.Dispose();
            throw;
        }
    }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Meteo", "server", "db");

    public static MeteoDb FromConfiguration(IConfiguration config) =>
        new(string.IsNullOrWhiteSpace(config["Storage:DataDirectory"]) ? DefaultDirectory : config["Storage:DataDirectory"]!);

    public string DataDirectory { get; }

    /// <summary>Snapshot for reading (does not block writers).</summary>
    public IObjectDBTransaction Read() => _odb.StartReadOnlyTransaction();

    /// <summary>The single writing transaction – waits until the previous writer finishes. Call <c>Commit()</c>.</summary>
    public IObjectDBTransaction Write() => _odb.StartWritingTransaction(false).AsTask().GetAwaiter().GetResult();

    public T Read<T>(Func<IObjectDBTransaction, T> action)
    {
        using var tr = Read();
        return action(tr);
    }

    public T Write<T>(Func<IObjectDBTransaction, T> action)
    {
        using var tr = Write();
        var result = action(tr);
        tr.Commit();
        return result;
    }

    public void Write(Action<IObjectDBTransaction> action) => Write(tr => { action(tr); return 0; });

    // ---- settings (small named values) ----------------------------------------------------------------------

    public static string? GetSetting(IObjectDBTransaction tr, string key) => tr.GetRelation<ISettingTable>().FindByIdOrDefault(key)?.Value;

    public static void SetSetting(IObjectDBTransaction tr, string key, string value) =>
        tr.GetRelation<ISettingTable>().Upsert(new SettingRow { Key = key, Value = value });

    public void Dispose()
    {
        _odb.Dispose();
        _kv.Dispose();
        _files.Dispose();
        _lock.Dispose();
    }
}
