using System.Text.Json;
using CanliSkor.Api.Contracts;
using CanliSkor.Api.Hubs;
using CanliSkor.Api.Security;
using CanliSkor.Core.Accounts;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Services;
using Microsoft.AspNetCore.Mvc;

namespace CanliSkor.Api.Endpoints;

/// <param name="Version">What the change is based on; 409 if there has been another since. Left out: change whatever is there.</param>
public sealed record PreferencesRequest(string? Language, string? Theme, bool? ShowOdds, int? Version);

public sealed record FavoriteTeamRequest(string? LeagueCode);

/// <param name="Alerts">Names such as "goal" (<see cref="PlayerAlertNames"/>); left out: all there are.</param>
/// <param name="Muted">Nothing for now; what was chosen is kept.</param>
public sealed record FavoritePlayerRequest(string? LeagueCode, IReadOnlyList<string?>? Alerts, bool Muted = false);

/// <param name="Preference">"watch" or "mute".</param>
public sealed record MatchPreferenceRequest(string? LeagueCode, DateTimeOffset? Kickoff, string? Preference);

public sealed record DeleteAccountRequest(string? Password);

/// <param name="ConnectionId">The page's own connection to the live scores.</param>
public sealed record LiveRequest(string? ConnectionId);

/// <param name="ImportId">Made up by the page and kept for every further try, so the same transfer counts once.</param>
public sealed record ImportRequest(
    Guid ImportId, IReadOnlyList<ImportTeam?>? Teams, IReadOnlyList<string?>? Leagues, IReadOnlyList<ImportMatch?>? Matches, PreferencesRequest? Preferences,
    IReadOnlyList<ImportPlayer?>? Players = null);

public sealed record ImportTeam(string? TeamId, string? LeagueCode);

public sealed record ImportPlayer(string? PlayerId, string? LeagueCode, IReadOnlyList<string?>? Alerts, bool Muted = false);

public sealed record ImportMatch(string? MatchId, string? LeagueCode, DateTimeOffset? Kickoff, string? Preference);

public sealed record BootstrapResponse(
    UserResponse User, UserPreferences Preferences, FavoritesResponse Favorites, IReadOnlyList<MatchPreferenceResponse> Matches);

public sealed record FavoritesResponse(
    IReadOnlyList<FavoriteTeamResponse> Teams, IReadOnlyList<FavoriteLeagueResponse> Leagues, IReadOnlyList<FavoritePlayerResponse> Players);

/// <param name="Name">From the data source; null while that can't be asked. The favourite is there all the same.</param>
public sealed record FavoriteTeamResponse(string TeamId, string LeagueCode, string? Name, string? LogoUrl);

/// <param name="Name">Only if the player has been looked up lately, else null: /api/players tells the rest.</param>
/// <param name="Team">Where the player is now; the same.</param>
public sealed record FavoritePlayerResponse(
    string PlayerId, string LeagueCode, IReadOnlyList<string> Alerts, bool Muted, string? Name, TeamResponse? Team);

public sealed record FavoriteLeagueResponse(string Code, string Name);

public sealed record MatchPreferenceResponse(string MatchId, string LeagueCode, DateTimeOffset Kickoff, string Preference);

/// <param name="IsCurrent">The one this very request came with.</param>
public sealed record SessionInfoResponse(
    Guid Id, Guid DeviceId, string Platform, string? DeviceName, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, DateTimeOffset ExpiresAt, bool IsCurrent);

public sealed record DeviceResponse(
    Guid Id, string Platform, string? Name, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, int Sessions, bool HasNotifications, bool IsCurrent);

/// <summary>
/// Somebody's own account. Whose it is comes from the session alone: no address, body or query has a place for an
/// account's id, and what belongs to somebody else is answered like what doesn't exist.
/// </summary>
public static class MeEndpoints
{
    /// <summary>The live connection of the page that makes a change, so that it isn't told about its own.</summary>
    public const string ConnectionHeader = "X-Live-Connection";

    private const long MaxImportBytes = 64 * 1024;

    /// <summary>A name is an extra: the favourites don't wait for the data source longer than this.</summary>
    private static readonly TimeSpan NamePatience = TimeSpan.FromSeconds(2);

    private static readonly JsonSerializerOptions ReadableJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static IEndpointRouteBuilder MapMeEndpoints(this IEndpointRouteBuilder app)
    {
        if (!app.ServiceProvider.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IAccountStore)))
        {
            return app; // AuthEndpoints answers for these too.
        }

        var group = app.MapAccountGroup("/api/me", "Account").RequireSession();
        group.RequireRateLimiting(RateLimits.Account);

        group.MapGet("", (HttpContext context) => UserOf(context));

        // Everything a page needs to start with, in one go.
        group.MapGet("/bootstrap", async (HttpContext context, UserDataService data, LeagueInfoService leagues, CancellationToken ct) =>
        {
            var own = await data.LoadAsync(UserId(context), ct);
            return new BootstrapResponse(UserOf(context), own.Preferences, await WithNamesAsync(own, leagues, ct), [.. own.Matches.Select(ToResponse)]);
        });

        var changes = group.MapGroup("");
        changes.AddEndpointFilter(AnnounceAsync);

        changes.MapPatch("/preferences", async (PreferencesRequest request, HttpContext context, UserDataService data, CancellationToken ct) =>
        {
            var (problem, preferences) = await data.ChangePreferencesAsync(
                UserId(context), new PreferenceChange(request.Language, request.Theme, request.ShowOdds, request.Version), ct);
            return problem is null ? TypedResults.Ok(preferences) : AccountAnswers.Refusal(problem.Code);
        });

        group.MapGet("/favorites", async (HttpContext context, UserDataService data, LeagueInfoService leagues, CancellationToken ct) =>
            await WithNamesAsync(await data.LoadAsync(UserId(context), ct), leagues, ct));

        changes.MapPut("/favorites/teams/{teamId}", async (string teamId, FavoriteTeamRequest request, HttpContext context, UserDataService data, CancellationToken ct) =>
            Done(await data.AddTeamAsync(UserId(context), teamId, request.LeagueCode, ct)));

        changes.MapDelete("/favorites/teams/{teamId}", async (string teamId, HttpContext context, UserDataService data, CancellationToken ct) =>
        {
            await data.RemoveTeamAsync(UserId(context), teamId, ct);
            return TypedResults.NoContent();
        });

        changes.MapPut("/favorites/players/{playerId}", async (string playerId, FavoritePlayerRequest request, HttpContext context, UserDataService data, CancellationToken ct) =>
            Done(await data.SetPlayerAsync(UserId(context), playerId, request.LeagueCode, request.Alerts, request.Muted, ct)));

        changes.MapDelete("/favorites/players/{playerId}", async (string playerId, HttpContext context, UserDataService data, CancellationToken ct) =>
        {
            await data.RemovePlayerAsync(UserId(context), playerId, ct);
            return TypedResults.NoContent();
        });

        changes.MapPut("/favorites/leagues/{code}", async (string code, HttpContext context, UserDataService data, CancellationToken ct) =>
            Done(await data.AddLeagueAsync(UserId(context), code, ct)));

        changes.MapDelete("/favorites/leagues/{code}", async (string code, HttpContext context, UserDataService data, CancellationToken ct) =>
        {
            await data.RemoveLeagueAsync(UserId(context), code, ct);
            return TypedResults.NoContent();
        });

        changes.MapPut("/matches/{matchId}/preference", async (
            string matchId, MatchPreferenceRequest request, HttpContext context, UserDataService data, CancellationToken ct) =>
            Done(await data.SetMatchAsync(UserId(context), matchId, request.LeagueCode, request.Kickoff, request.Preference, ct)));

        changes.MapDelete("/matches/{matchId}/preference", async (string matchId, HttpContext context, UserDataService data, CancellationToken ct) =>
        {
            await data.RemoveMatchAsync(UserId(context), matchId, ct);
            return TypedResults.NoContent();
        });

        group.MapGet("/sessions", async (HttpContext context, IAccountStore store, TimeProvider time, CancellationToken ct) =>
        {
            var current = context.SignedIn().Session;
            return (await store.SessionsAsync(current.UserId, time.GetUtcNow(), ct)).Select(s => new SessionInfoResponse(
                s.Id, s.DeviceId, s.Platform, s.DeviceName, s.CreatedAt, s.LastSeenAt, s.ExpiresAt, s.Id == current.Id)).ToList();
        });

        group.MapDelete("/sessions/{sessionId:guid}", async (Guid sessionId, HttpContext context, AccountService accounts, CancellationToken ct) =>
            await accounts.EndSessionAsync(UserId(context), sessionId, ct) ? Results.NoContent() : Results.NotFound());

        group.MapGet("/devices", async (HttpContext context, IAccountStore store, TimeProvider time, CancellationToken ct) =>
        {
            var current = context.SignedIn().Session;
            return (await store.DevicesAsync(current.UserId, time.GetUtcNow(), ct)).Select(d => new DeviceResponse(
                d.Id, d.Platform, d.Name, d.CreatedAt, d.LastSeenAt, d.Sessions, d.HasNotifications, d.Id == current.DeviceId)).ToList();
        });

        group.MapDelete("/devices/{deviceId:guid}", async (Guid deviceId, HttpContext context, AccountService accounts, CancellationToken ct) =>
            await accounts.RemoveDeviceAsync(UserId(context), deviceId, ct) ? Results.NoContent() : Results.NotFound());

        // This device's notifications are the account's from now on.
        group.MapPut("/push/{id:guid}", PushEndpoints.LinkAsync);

        // From now on this page hears when the account changes elsewhere.
        group.MapPost("/live", (LiveRequest request, HttpContext context, AccountConnections connections) =>
        {
            var session = context.SignedIn().Session;
            return connections.Follow(request.ConnectionId ?? "", session.UserId, session.DeviceId)
                ? Results.NoContent()
                : SessionAccess.Problem(StatusCodes.Status404NotFound, "unknown_connection");
        });

        changes.MapPost("/import", async (ImportRequest request, HttpContext context, UserDataService data, CancellationToken ct) =>
        {
            var (problem, result) = await data.ImportAsync(UserId(context), request.ImportId, Read(request), ct);
            return problem is null ? TypedResults.Ok(result) : AccountAnswers.Refusal(problem.Code);
        }).WithMaxRequestBodySize(MaxImportBytes);

        // Everything there is about the person, except what would let somebody else in (the hashes).
        group.MapGet("/export", async (
            HttpContext context, UserDataService data, IAccountStore store, IUserDataStore userData, TimeProvider time, CancellationToken ct) =>
        {
            var (userId, now) = (UserId(context), time.GetUtcNow());
            var own = await data.LoadAsync(userId, ct);
            var file = JsonSerializer.SerializeToUtf8Bytes(
                new
                {
                    exportedAt = now,
                    user = UserOf(context),
                    own.Preferences,
                    favoriteTeams = own.Teams,
                    favoriteLeagues = own.Leagues,
                    favoritePlayers = own.Players.Select(player => new { player.PlayerId, player.LeagueCode, alerts = PlayerAlertNames.Of(player.Alerts), player.Muted }),
                    matches = own.Matches.Select(ToResponse),
                    sessions = await store.SessionsAsync(userId, now, ct),
                    devices = await store.DevicesAsync(userId, now, ct),
                    imports = await userData.ImportsAsync(userId, ct),
                },
                ReadableJson);
            return TypedResults.File(file, "application/json", "canliskor.json");
        });

        group.MapDelete("", async (
            [FromBody] DeleteAccountRequest request, HttpContext context, AccountService accounts, PasswordAttempts attempts, CancellationToken ct) =>
        {
            var userId = UserId(context);
            if (attempts.IsOneTooMany(context, userId.ToString()))
            {
                return AccountAnswers.TooManyAttempts(context);
            }

            if (!await accounts.DeleteAsync(userId, request.Password, ct))
            {
                return AccountAnswers.Refusal("wrong_password");
            }

            SessionAccess.RemoveCookie(context);
            return TypedResults.NoContent();
        }).RequireRateLimiting(RateLimits.Password);

        return app;
    }

    private static Guid UserId(HttpContext context) => context.SignedIn().Session.UserId;

    private static UserResponse UserOf(HttpContext context)
    {
        var session = context.SignedIn().Session;
        return UserResponse.Of(session.UserId, session.Email, session.AccountCreatedAt);
    }

    /// <summary>After every change that went through, whichever endpoint made it.</summary>
    private static async ValueTask<object?> AnnounceAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        if (result is IStatusCodeHttpResult { StatusCode: < 300 })
        {
            var http = context.HttpContext;
            await http.RequestServices.GetRequiredService<AccountEvents>().ChangedAsync(UserId(http), http.Request.Headers[ConnectionHeader]);
        }

        return result;
    }

    private static IResult Done(AccountProblem? problem) => problem is null ? TypedResults.NoContent() : AccountAnswers.Refusal(problem.Code);

    private static MatchPreferenceResponse ToResponse(MatchPreference match) => new(match.MatchId, match.LeagueCode, match.Kickoff, match.Kind);

    private static async Task<FavoritesResponse> WithNamesAsync(UserData own, LeagueInfoService leagues, CancellationToken cancellationToken)
    {
        var teams = await leagues.FindTeamsAsync([.. own.Teams.Select(t => (t.LeagueCode, t.TeamId))], NamePatience, cancellationToken);
        var players = await leagues.KnownPlayersAsync(own.Players.Select(player => player.PlayerId), cancellationToken);
        var names = own.Leagues.Count == 0 ? [] : (await leagues.GetLeaguesAsync(cancellationToken)).ToDictionary(l => l.Code, l => l.Name);
        return new FavoritesResponse(
            [.. own.Teams.Select(t => new FavoriteTeamResponse(t.TeamId, t.LeagueCode, teams.GetValueOrDefault(t.TeamId)?.Name, teams.GetValueOrDefault(t.TeamId)?.LogoUrl))],
            [.. own.Leagues.Select(code => new FavoriteLeagueResponse(code, names.GetValueOrDefault(code) ?? code))],
            [.. own.Players.Select(player => new FavoritePlayerResponse(
                player.PlayerId, player.LeagueCode, PlayerAlertNames.Of(player.Alerts), player.Muted,
                players.GetValueOrDefault(player.PlayerId)?.Name, players.GetValueOrDefault(player.PlayerId)?.Team?.ToResponse()))]);
    }

    /// <summary>Gaps become empty values, which are then refused one by one with a reason.</summary>
    private static ImportData Read(ImportRequest request) => new(
        [.. (request.Teams ?? []).Select(t => new FavoriteTeam(t?.TeamId ?? "", t?.LeagueCode ?? ""))],
        [.. (request.Leagues ?? []).Select(l => l ?? "")],
        [.. (request.Matches ?? []).Select(m => new MatchPreference(m?.MatchId ?? "", m?.LeagueCode ?? "", m?.Kickoff ?? default, m?.Preference ?? ""))],
        request.Preferences?.Language, request.Preferences?.Theme, request.Preferences?.ShowOdds,
        request.Players is not { Count: > 0 } players ? null : [.. players.Select(p => new FavoritePlayer(
            p?.PlayerId ?? "", p?.LeagueCode ?? "", p?.Alerts is null ? PlayerAlerts.All : PlayerAlertNames.Parse(p.Alerts), p?.Muted ?? false))]);
}
