using Meteo.Api.Cqrs;

namespace Meteo.Api.Turnpoints;

/// <summary>Replaces the turn point file (SeeYou .cup as uploaded).</summary>
public sealed record UploadTurnpointsCommand(string FileName, byte[] Content, string User) : ICommand<TurnpointState>;

public sealed record DeleteTurnpointsCommand : ICommand;

/// <summary>GeoJSON points of the turn points, with their ETag.</summary>
public sealed record GetTurnpointsQuery : IQuery<(byte[] Json, string ETag)>;

internal sealed class TurnpointHandlers(TurnpointService turnpoints) :
    ICommandHandler<UploadTurnpointsCommand, TurnpointState>,
    ICommandHandler<DeleteTurnpointsCommand>,
    IQueryHandler<GetTurnpointsQuery, (byte[] Json, string ETag)>
{
    public Task<TurnpointState> HandleAsync(UploadTurnpointsCommand c, CancellationToken ct) =>
        Task.FromResult(turnpoints.Upload(c.FileName, c.Content, c.User));

    public Task HandleAsync(DeleteTurnpointsCommand c, CancellationToken ct)
    {
        turnpoints.Delete();
        return Task.CompletedTask;
    }

    public Task<(byte[] Json, string ETag)> HandleAsync(GetTurnpointsQuery q, CancellationToken ct) => Task.FromResult(turnpoints.GeoJson);
}
