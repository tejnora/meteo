using Meteo.Api.Cqrs;

namespace Meteo.Api.Forecast.Commands;

/// <summary>
/// Downloads the latest ICON-D2 / ICON-EU runs and processes them. <see cref="Trigger"/> is recorded in the update history.
/// Result: null = another update is already running, otherwise whether the update succeeded.
/// </summary>
public sealed record UpdateForecastCommand(string Trigger) : ICommand<bool?>;

internal sealed class UpdateForecastHandler(ForecastHost host) : ICommandHandler<UpdateForecastCommand, bool?>
{
    public Task<bool?> HandleAsync(UpdateForecastCommand command, CancellationToken ct) => host.UpdateAsync(command.Trigger, ct);
}
