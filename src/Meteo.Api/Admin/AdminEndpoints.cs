using System.Security.Claims;
using System.Threading.RateLimiting;
using Meteo.Api.Aerodromes;
using Meteo.Api.Airspaces;
using Meteo.Api.Cqrs;
using Meteo.Api.Forecast;
using Meteo.Api.Forecast.Commands;
using Meteo.Api.Turnpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Meteo.Api.Admin;

/// <summary>Administration API under /api/admin: cookie login, users, forecast update schedule, manual update.</summary>
public static class AdminEndpoints
{
    private const string StampClaim = "meteo:stamp";
    private const string LoginRateLimit = "admin-login";

    public sealed record LoginRequest(string Username, string Password);
    public sealed record CreateUserRequest(string Username, string Password);
    public sealed record UpdateUserRequest(string? NewUsername, string? NewPassword);
    public sealed record ScheduleRequest(IReadOnlyList<string> Times);
    public sealed record AirspaceSettingsRequest(double? MaxHeightM);

    public static IServiceCollection AddAdmin(this IServiceCollection services)
    {
        services.AddSingleton<AdminStore>();
        services.AddAuthorization();
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.Cookie.Name = "meteo_admin";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict; // no cross-site requests carry the session (CSRF)
                o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                o.Cookie.Path = "/api/admin";
                o.ExpireTimeSpan = TimeSpan.FromHours(12);
                o.SlidingExpiration = true;
                // an API answers 401/403 instead of redirecting to a login page
                o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
                o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
                // a changed password or name (or a deleted user) ends all other sessions of that user
                o.Events.OnValidatePrincipal = async ctx =>
                {
                    var store = ctx.HttpContext.RequestServices.GetRequiredService<AdminStore>();
                    var user = ctx.Principal?.Identity?.Name is { } name ? store.FindUser(name) : null;
                    if (user is null || user.SecurityStamp != ctx.Principal!.FindFirstValue(StampClaim))
                    {
                        ctx.RejectPrincipal();
                        await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    }
                };
            });
        // brute-force protection: 10 login attempts per 5 minutes and client address
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(LoginRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(5), QueueLimit = 0 }));
        });
        return services;
    }

    public static void MapAdmin(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin").AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(ctx); }
            catch (AdminException ex) { return Results.Problem(detail: ex.Message, statusCode: ex.StatusCode); }
        });

        admin.MapPost("/login", async (LoginRequest req, IDispatcher d, HttpContext http, CancellationToken ct) =>
        {
            var user = await d.SendAsync(new LoginCommand(req.Username ?? "", req.Password ?? ""), ct);
            if (user is null) return Results.Problem(detail: "Nesprávné jméno nebo heslo.", statusCode: StatusCodes.Status401Unauthorized);
            await SignInAsync(http, user);
            return Results.Ok(new SessionDto(user.Username, user.IsDefaultPassword));
        }).RequireRateLimiting(LoginRateLimit);

        admin.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        });

        var secured = admin.MapGroup("").RequireAuthorization();

        secured.MapGet("/me", (HttpContext http, AdminStore store) =>
            store.FindUser(http.User.Identity!.Name!) is { } u ? Results.Ok(new SessionDto(u.Username, u.IsDefaultPassword)) : Results.Unauthorized());

        secured.MapGet("/status", (IDispatcher d, CancellationToken ct) => d.QueryAsync(new GetAdminStatusQuery(), ct));

        secured.MapPost("/update", (HttpContext http, ForecastHost host, IServiceScopeFactory scopes, IHostApplicationLifetime life) =>
        {
            if (host.IsUpdating) return Results.Problem(detail: "Aktualizace už běží.", statusCode: StatusCodes.Status409Conflict);
            var trigger = $"ručně: {http.User.Identity!.Name}";
            // runs in the background (minutes); progress via GET /status. Own scope – the request scope ends now.
            _ = Task.Run(async () =>
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(new UpdateForecastCommand(trigger), life.ApplicationStopping);
            });
            return Results.Accepted("/api/admin/status");
        });

        secured.MapPost("/aerodromes/import", (HttpContext http, AerodromeImporter importer, IServiceScopeFactory scopes, IHostApplicationLifetime life) =>
        {
            if (importer.IsRunning) return Results.Problem(detail: "Import letišť už běží.", statusCode: StatusCodes.Status409Conflict);
            var trigger = $"ručně: {http.User.Identity!.Name}";
            _ = Task.Run(async () =>
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(new ImportAerodromesCommand(trigger), life.ApplicationStopping);
            });
            return Results.Accepted("/api/admin/status");
        });

        // the OpenAir file as the raw request body (?name=file name); decoded on the server (UTF-8 or Windows-1250)
        secured.MapPost("/airspaces", async (string? name, HttpContext http, IDispatcher d, CancellationToken ct) =>
        {
            if (http.Request.ContentLength > AirspaceService.MaxFileBytes)
                throw new AdminException($"Soubor je větší než {AirspaceService.MaxFileBytes / 1024 / 1024} MB.");
            using var ms = new MemoryStream();
            await http.Request.Body.CopyToAsync(ms, ct);
            if (ms.Length > AirspaceService.MaxFileBytes) throw new AdminException($"Soubor je větší než {AirspaceService.MaxFileBytes / 1024 / 1024} MB.");
            return Results.Ok(await d.SendAsync(new UploadAirspacesCommand(name ?? "", ms.ToArray(), http.User.Identity!.Name!), ct));
        });

        secured.MapPut("/airspaces/settings", async (AirspaceSettingsRequest req, IDispatcher d, CancellationToken ct) =>
        {
            await d.SendAsync(new SetAirspaceMaxHeightCommand(req.MaxHeightM), ct);
            return Results.NoContent();
        });

        secured.MapDelete("/airspaces", async (IDispatcher d, CancellationToken ct) =>
        {
            await d.SendAsync(new DeleteAirspacesCommand(), ct);
            return Results.NoContent();
        });

        // SeeYou .cup files as the raw request body (?name=file name): /turnpoints of the ridge forecast, /mappoints general
        foreach (var (path, set) in new[] { ("/turnpoints", TurnpointSet.Slope), ("/mappoints", TurnpointSet.Map) })
        {
            secured.MapPost(path, async (string? name, HttpContext http, IDispatcher d, CancellationToken ct) =>
            {
                if (http.Request.ContentLength > TurnpointService.MaxFileBytes)
                    throw new AdminException($"Soubor je větší než {TurnpointService.MaxFileBytes / 1024 / 1024} MB.");
                using var ms = new MemoryStream();
                await http.Request.Body.CopyToAsync(ms, ct);
                if (ms.Length > TurnpointService.MaxFileBytes) throw new AdminException($"Soubor je větší než {TurnpointService.MaxFileBytes / 1024 / 1024} MB.");
                return Results.Ok(await d.SendAsync(new UploadTurnpointsCommand(name ?? "", ms.ToArray(), http.User.Identity!.Name!, set), ct));
            });

            secured.MapDelete(path, async (IDispatcher d, CancellationToken ct) =>
            {
                await d.SendAsync(new DeleteTurnpointsCommand(set), ct);
                return Results.NoContent();
            });
        }

        secured.MapPut("/schedule", async (ScheduleRequest req, IDispatcher d, CancellationToken ct) =>
        {
            await d.SendAsync(new SetScheduleCommand(req.Times ?? []), ct);
            return Results.NoContent();
        });

        secured.MapGet("/users", (IDispatcher d, CancellationToken ct) => d.QueryAsync(new GetUsersQuery(), ct));

        secured.MapPost("/users", async (CreateUserRequest req, IDispatcher d, CancellationToken ct) =>
        {
            var user = await d.SendAsync(new CreateUserCommand(req.Username ?? "", req.Password ?? ""), ct);
            return Results.Created($"/api/admin/users/{Uri.EscapeDataString(user.Username)}", user);
        });

        secured.MapPut("/users/{username}", async (string username, UpdateUserRequest req, IDispatcher d, HttpContext http, CancellationToken ct) =>
        {
            string? newName = string.IsNullOrWhiteSpace(req.NewUsername) ? null : req.NewUsername;
            string? newPassword = string.IsNullOrEmpty(req.NewPassword) ? null : req.NewPassword;
            if (newName is null && newPassword is null) throw new AdminException("Zadejte nové jméno nebo heslo.");
            var user = await d.SendAsync(new UpdateUserCommand(username, newName, newPassword), ct);
            // the stamp changed – keep the current session valid when users edit themselves
            if (string.Equals(username, http.User.Identity!.Name, StringComparison.OrdinalIgnoreCase)) await SignInAsync(http, user);
            return Results.Ok(new UserDto(user.Username, user.CreatedUtc, user.LastLoginUtc, user.IsDefaultPassword));
        });

        secured.MapDelete("/users/{username}", async (string username, IDispatcher d, HttpContext http, CancellationToken ct) =>
        {
            await d.SendAsync(new DeleteUserCommand(username, http.User.Identity!.Name!), ct);
            return Results.NoContent();
        });
    }

    private static Task SignInAsync(HttpContext http, StoredUser user)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, user.Username), new Claim(StampClaim, user.SecurityStamp)],
            CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    }
}
