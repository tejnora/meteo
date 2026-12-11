using Meteo.Api.Aerodromes;
using Meteo.Api.Airspaces;
using Meteo.Api.Cqrs;
using Meteo.Api.Forecast;

namespace Meteo.Api.Admin;

// ---- DTOs --------------------------------------------------------------------------------------------------

public sealed record UserDto(string Username, DateTime CreatedUtc, DateTime? LastLoginUtc, bool IsDefaultPassword);

public sealed record SessionDto(string Username, bool IsDefaultPassword);

public sealed record AdminStatusDto(
    UpdateState Update,
    DateTime? ForecastCreatedUtc,
    string? ModelRuns,
    UpdateRecordDto? LastUpdate,
    UpdateRecordDto? LastSuccessfulUpdate,
    IReadOnlyList<UpdateRecordDto> History,
    IReadOnlyList<string> Schedule,
    bool AutoUpdateEnabled,
    DateTime? NextUpdateUtc,
    string TimeZone,
    AerodromeImportState Aerodromes,
    AirspaceState Airspaces,
    Meteo.Api.Turnpoints.TurnpointState Turnpoints,
    Meteo.Api.Turnpoints.TurnpointState MapPoints,
    string Version);

public sealed record UpdateRecordDto(DateTime StartUtc, DateTime EndUtc, double DurationSeconds, bool Ok, string? Error, string Trigger, string? Models)
{
    public static UpdateRecordDto From(UpdateRecord r) => new(r.StartUtc, r.EndUtc, Math.Round(r.DurationSeconds, 1), r.Ok, r.Error, r.Trigger, r.Models);
}

/// <summary>Credentials check; the endpoint then issues the session cookie. Null = wrong name or password.</summary>
public sealed record LoginCommand(string Username, string Password) : ICommand<StoredUser?>;

public sealed record CreateUserCommand(string Username, string Password) : ICommand<UserDto>;

/// <summary>Rename and/or new password (null = unchanged).</summary>
public sealed record UpdateUserCommand(string Username, string? NewUsername, string? NewPassword) : ICommand<StoredUser>;

public sealed record DeleteUserCommand(string Username, string CurrentUser) : ICommand;

public sealed record SetScheduleCommand(IReadOnlyList<string> Times) : ICommand;

public sealed record GetUsersQuery : IQuery<IReadOnlyList<UserDto>>;

public sealed record GetAdminStatusQuery : IQuery<AdminStatusDto>;

// ---- handlers ----------------------------------------------------------------------------------------------

internal sealed class AdminHandlers(AdminStore store, ForecastHost host, AerodromeImporter aerodromes, AirspaceService airspaces, Meteo.Api.Turnpoints.TurnpointService turnpoints, IConfiguration config) :
    ICommandHandler<LoginCommand, StoredUser?>,
    ICommandHandler<CreateUserCommand, UserDto>,
    ICommandHandler<UpdateUserCommand, StoredUser>,
    ICommandHandler<DeleteUserCommand>,
    ICommandHandler<SetScheduleCommand>,
    IQueryHandler<GetUsersQuery, IReadOnlyList<UserDto>>,
    IQueryHandler<GetAdminStatusQuery, AdminStatusDto>
{
    private static UserDto ToDto(StoredUser u) => new(u.Username, u.CreatedUtc, u.LastLoginUtc, u.IsDefaultPassword);

    // password hashing is deliberately slow (~0.3 s) – keep it off the request thread pool's hot path
    public Task<StoredUser?> HandleAsync(LoginCommand c, CancellationToken ct) => Task.Run(() => store.VerifyLogin(c.Username, c.Password), ct);

    public Task<UserDto> HandleAsync(CreateUserCommand c, CancellationToken ct) => Task.Run(() => ToDto(store.AddUser(c.Username, c.Password)), ct);

    public Task<StoredUser> HandleAsync(UpdateUserCommand c, CancellationToken ct) =>
        Task.Run(() => store.UpdateUser(c.Username, c.NewUsername, c.NewPassword), ct);

    public Task HandleAsync(DeleteUserCommand c, CancellationToken ct)
    {
        store.DeleteUser(c.Username, c.CurrentUser);
        return Task.CompletedTask;
    }

    public Task HandleAsync(SetScheduleCommand c, CancellationToken ct)
    {
        store.SetSchedule(c.Times);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<UserDto>> HandleAsync(GetUsersQuery q, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<UserDto>>(store.Users.OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase).Select(ToDto).ToList());

    public Task<AdminStatusDto> HandleAsync(GetAdminStatusQuery q, CancellationToken ct)
    {
        var history = store.History;
        var schedule = store.Schedule;
        bool auto = ForecastUpdateWorker.AutoUpdateEnabled(config);
        var tz = host.Service.Options.TimeZone;
        return Task.FromResult(new AdminStatusDto(
            host.State,
            host.Service.Current?.CreatedUtc,
            host.ModelRuns(),
            history.FirstOrDefault() is { } last ? UpdateRecordDto.From(last) : null,
            history.FirstOrDefault(h => h.Ok) is { } ok ? UpdateRecordDto.From(ok) : null,
            history.Take(30).Select(UpdateRecordDto.From).ToList(),
            schedule.Select(t => t.ToString("HH:mm")).ToList(),
            auto,
            auto ? UpdateSchedule.NextRunUtc(schedule, DateTime.UtcNow, tz) : null,
            tz.Id,
            aerodromes.State,
            airspaces.State,
            turnpoints.State(Meteo.Api.Turnpoints.TurnpointSet.Slope),
            turnpoints.State(Meteo.Api.Turnpoints.TurnpointSet.Map),
            AppInfo.Version));
    }
}
