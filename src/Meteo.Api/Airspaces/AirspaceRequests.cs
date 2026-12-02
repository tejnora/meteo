using Meteo.Api.Cqrs;

namespace Meteo.Api.Airspaces;

/// <summary>Replaces the airspace file (OpenAir text as uploaded).</summary>
public sealed record UploadAirspacesCommand(string FileName, byte[] Content, string User) : ICommand<AirspaceState>;

/// <summary>Airspaces whose lower limit is at or above this height (m AMSL) are hidden; null = show all.</summary>
public sealed record SetAirspaceMaxHeightCommand(double? MaxHeightM) : ICommand;

public sealed record DeleteAirspacesCommand : ICommand;

/// <summary>GeoJSON outlines of the airspaces shown on the map, with their ETag.</summary>
public sealed record GetAirspacesQuery : IQuery<(byte[] Json, string ETag)>;

internal sealed class AirspaceHandlers(AirspaceService airspaces) :
    ICommandHandler<UploadAirspacesCommand, AirspaceState>,
    ICommandHandler<SetAirspaceMaxHeightCommand>,
    ICommandHandler<DeleteAirspacesCommand>,
    IQueryHandler<GetAirspacesQuery, (byte[] Json, string ETag)>
{
    public Task<AirspaceState> HandleAsync(UploadAirspacesCommand c, CancellationToken ct) =>
        Task.Run(() => airspaces.Upload(c.FileName, c.Content, c.User), ct);

    public Task HandleAsync(SetAirspaceMaxHeightCommand c, CancellationToken ct)
    {
        airspaces.SetMaxHeight(c.MaxHeightM);
        return Task.CompletedTask;
    }

    public Task HandleAsync(DeleteAirspacesCommand c, CancellationToken ct)
    {
        airspaces.Delete();
        return Task.CompletedTask;
    }

    public Task<(byte[] Json, string ETag)> HandleAsync(GetAirspacesQuery q, CancellationToken ct) => Task.FromResult(airspaces.GeoJson);
}
