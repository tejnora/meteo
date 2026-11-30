using Meteo.Api.Cqrs;

namespace Meteo.Api.Forecast.Commands;

/// <summary>Downloads the latest ICON-D2 / ICON-EU runs and processes them (no-op while another update runs).</summary>
public sealed record UpdateForecastCommand : ICommand;

internal sealed class UpdateForecastHandler(ForecastHost host) : ICommandHandler<UpdateForecastCommand>
{
    public Task HandleAsync(UpdateForecastCommand command, CancellationToken ct) => host.UpdateAsync(ct);
}
