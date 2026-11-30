using Meteo.Api.Cqrs;
using Meteo.Api.Forecast.Commands;

namespace Meteo.Api.Forecast;

/// <summary>
/// Loads the cached forecast at start-up and keeps it fresh: whenever the forecast is older than
/// <c>Forecast:UpdateIntervalHours</c> (default 3 h – ICON-D2 runs every 3 h) it sends <see cref="UpdateForecastCommand"/>.
/// After a failure (DWD unreachable, run not complete yet) it retries after <c>Forecast:RetryMinutes</c>.
/// </summary>
internal sealed class ForecastUpdateWorker(ForecastHost host, IServiceScopeFactory scopes, IConfiguration config, ILogger<ForecastUpdateWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (await Task.Run(host.LoadCached, stoppingToken))
            log.LogInformation("Loaded cached forecast created {Created:u}", host.Service.Current!.CreatedUtc);

        if (!config.GetValue("Forecast:AutoUpdate", true)) return;
        var interval = TimeSpan.FromHours(config.GetValue("Forecast:UpdateIntervalHours", 3.0));
        var retry = TimeSpan.FromMinutes(config.GetValue("Forecast:RetryMinutes", 20.0));

        while (!stoppingToken.IsCancellationRequested)
        {
            var created = host.Service.Current?.CreatedUtc;
            var wait = created is null ? TimeSpan.Zero : created.Value + interval - DateTime.UtcNow;
            if (wait <= TimeSpan.Zero)
            {
                log.LogInformation("Updating forecast");
                using (var scope = scopes.CreateScope())
                    await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(new UpdateForecastCommand(), stoppingToken);
                wait = host.State.LastError is null ? interval : retry;
            }
            await Task.Delay(wait, stoppingToken);
        }
    }
}
