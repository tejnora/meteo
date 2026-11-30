using Meteo.Api.Admin;
using Meteo.Api.Cqrs;
using Meteo.Api.Forecast.Commands;

namespace Meteo.Api.Forecast;

/// <summary>
/// Loads the cached forecast at start-up and runs <see cref="UpdateForecastCommand"/> at the times of the schedule set in
/// the administration (local time). A slot missed while the server was down is caught up at once; after a failure
/// (DWD unreachable, run not complete yet) it retries after <c>Forecast:RetryMinutes</c>, unless the next slot comes first.
/// <c>Forecast:AutoUpdate = false</c> (Development) switches automatic updates off; manual updates still work.
/// </summary>
internal sealed class ForecastUpdateWorker(
    ForecastHost host, AdminStore store, IServiceScopeFactory scopes, IConfiguration config, ILogger<ForecastUpdateWorker> log)
    : BackgroundService
{
    public static bool AutoUpdateEnabled(IConfiguration config) => config.GetValue("Forecast:AutoUpdate", true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (await Task.Run(host.LoadCached, stoppingToken))
            log.LogInformation("Loaded cached forecast created {Created:u}", host.Service.Current!.CreatedUtc);

        if (!AutoUpdateEnabled(config)) return;
        var retry = TimeSpan.FromMinutes(config.GetValue("Forecast:RetryMinutes", 20.0));
        var tz = host.Service.Options.TimeZone;
        DateTime? retryAt = null;

        while (!stoppingToken.IsCancellationRequested)
        {
            var times = store.Schedule;
            var scheduleChanged = store.ScheduleChanged;
            var now = DateTime.UtcNow;
            var next = UpdateSchedule.NextRunUtc(times, now, tz);
            var previous = UpdateSchedule.PreviousRunUtc(times, now, tz);
            var lastAttempt = store.History.FirstOrDefault()?.StartUtc;

            DateTime? due;
            string trigger = "plán";
            if (previous is not null && (lastAttempt is null || lastAttempt < previous) && (host.Service.Current?.CreatedUtc ?? DateTime.MinValue) < previous)
            {
                due = now; // a scheduled slot was missed (server not running) – catch up now
                trigger = "plán (zmeškaný termín)";
            }
            else if (retryAt is not null && (next is null || retryAt < next))
            {
                due = retryAt;
                trigger = "plán (opakování po chybě)";
            }
            else due = next;

            using var wake = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, scheduleChanged);
            try
            {
                var wait = due is null ? Timeout.InfiniteTimeSpan : due.Value - now;
                if (wait > TimeSpan.Zero || wait == Timeout.InfiniteTimeSpan) await Task.Delay(wait, wake.Token);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                retryAt = null; // the schedule changed – plan again
                continue;
            }

            using var scope = scopes.CreateScope();
            var ok = await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(new UpdateForecastCommand(trigger), stoppingToken);
            // null = a manual update is running at the same time – wait for it, it counts as this slot
            while (ok is null && host.IsUpdating) await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            if (ok is null) ok = store.History.FirstOrDefault()?.Ok ?? false;
            retryAt = ok == false ? DateTime.UtcNow + retry : null;
        }
    }
}
