using System.Text.Json;
using Meteo.Core.Geo;
using Meteo.Core.Model;
using Meteo.Core.Storage;

namespace Meteo.Api.Storage;

/// <summary>
/// <see cref="IForecastStore"/> in BTDB: one row per valid hour plus an index in the settings. A new forecast replaces
/// the old one in a single transaction – a crash leaves either the old or the new forecast, never a mix.
/// </summary>
public sealed class BtdbForecastStore(MeteoDb db) : IForecastStore
{
    internal const string IndexKey = "forecast.index";

    private sealed record Index(DateTime CreatedUtc, GridDefinition Grid, int[] WindHeights, LatLonWindow? DetailWindow = null);

    public void Save(ForecastRun run)
    {
        // serialise outside the writing transaction (tens of MB)
        var rows = run.Hours.Select(h => new ForecastHourRow
        {
            ValidUtc = h.ValidUtc, Model = h.Model, RunUtc = h.RunUtc, Fields = FieldSerializer.ToBytes(h.Fields),
        }).ToList();
        var index = JsonSerializer.Serialize(new Index(run.CreatedUtc, run.Grid, run.WindHeights.ToArray(), run.DetailWindow));

        db.Write(tr =>
        {
            var hours = tr.GetRelation<IForecastHourTable>();
            foreach (var old in hours.ListById().Select(r => r.ValidUtc).ToList()) hours.RemoveById(old);
            foreach (var row in rows) hours.Insert(row);
            MeteoDb.SetSetting(tr, IndexKey, index);
        });
    }

    public ForecastRun? Load() => db.Read(tr =>
    {
        if (MeteoDb.GetSetting(tr, IndexKey) is not { } json || JsonSerializer.Deserialize<Index>(json) is not { } idx) return null;
        var run = new ForecastRun { Grid = idx.Grid, CreatedUtc = idx.CreatedUtc, WindHeights = idx.WindHeights, DetailWindow = idx.DetailWindow };
        foreach (var r in tr.GetRelation<IForecastHourTable>().ListById())
            run.Hours.Add(new ForecastHour
            {
                ValidUtc = DateTime.SpecifyKind(r.ValidUtc, DateTimeKind.Utc), Model = r.Model,
                RunUtc = DateTime.SpecifyKind(r.RunUtc, DateTimeKind.Utc), Fields = FieldSerializer.FromBytes(r.Fields),
            });
        return run;
    });

    public bool HasForecast => db.Read(tr => MeteoDb.GetSetting(tr, IndexKey) != null);

    public Dictionary<string, float[]>? LoadStatic(string key) =>
        db.Read(tr => tr.GetRelation<IStaticFieldsTable>().FindByIdOrDefault(key) is { } r ? FieldSerializer.FromBytes(r.Fields) : null);

    public void SaveStatic(string key, Dictionary<string, float[]> fields)
    {
        var bytes = FieldSerializer.ToBytes(fields);
        db.Write(tr => tr.GetRelation<IStaticFieldsTable>().Upsert(new StaticFieldsRow { Key = key, Fields = bytes }));
    }
}
