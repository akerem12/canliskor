using System.Text;
using CanliSkor.Api.Contracts;
using CanliSkor.Api.Security;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Accounts;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Services;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace CanliSkor.Api.Endpoints;

/// <param name="Players">At most <see cref="LeagueEndpoints.MaxPlayers"/>.</param>
public sealed record PlayersRequest(IReadOnlyList<WantedPlayer?>? Players);

public sealed record WantedPlayer(string? PlayerId, string? LeagueCode);

/// <param name="Players">Whoever could be found in time.</param>
/// <param name="Ratings">Whether there are player ratings, so that somebody can be told about them.</param>
public sealed record PlayersResponse(IReadOnlyList<PlayerSummaryResponse> Players, bool Ratings);

/// <param name="Team">Where the player is now. Null if that isn't known.</param>
public sealed record PlayerSummaryResponse(string PlayerId, string Name, string? Jersey, PlayerPosition? Position, TeamResponse? Team);

public static class LeagueEndpoints
{
    /// <summary>Each may cost a request to the data source; a page that wants more asks again.</summary>
    internal const int MaxPlayers = 10;

    /// <summary>A page has names of its own to show until then.</summary>
    private static readonly TimeSpan PlayersPatience = TimeSpan.FromSeconds(8);

    public static IEndpointRouteBuilder MapLeagueEndpoints(this IEndpointRouteBuilder app)
    {
        // Followed league codes, in display order. Clients use them to subscribe to the hub
        // before loading matches, so no update can slip through between the two.
        app.MapGet("/api/leagues", (IOptionsMonitor<FootballOptions> options) => options.CurrentValue.Leagues)
            .RequireRateLimiting(RateLimits.Read)
            .WithTags("Leagues");

        // Events and statistics of one match. ESPN match ids are numeric; anything else is a 404 without a provider call.
        app.MapGet("/api/leagues/{code}/matches/{id:regex(^[0-9]{{1,15}}$)}", async Task<Results<Ok<MatchDetailResponse>, NotFound, ProblemHttpResult>> (
            string code, string id, MatchDetailService details, IMatchDetailEnricher enricher, PlayerRatings ratings, CancellationToken ct) =>
        {
            try
            {
                return await details.GetAsync(code, id, ct) is { } snapshot
                    ? TypedResults.Ok(ratings.AddTo(snapshot with { Detail = await enricher.EnrichAsync(snapshot.Detail, ct) }).ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("Match details are temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Matches");

        // One match for the visitor's calendar. Opened as a link, so the phone's or the browser's own way of adding it is used.
        app.MapGet("/api/leagues/{code}/matches/{id:regex(^[0-9]{{1,15}}$)}/calendar.ics", async Task<Results<ContentHttpResult, NotFound, ProblemHttpResult>> (
            string code, string id, MatchDetailService details, IOptions<AccountOptions> site, TimeProvider time, HttpResponse response, CancellationToken ct) =>
        {
            try
            {
                if (await details.GetAsync(code, id, ct) is not { } snapshot
                    || MatchCalendar.Write(snapshot.Detail, site.Value.SiteUrl, time.GetUtcNow()) is not { } file)
                {
                    return TypedResults.NotFound();
                }

                // Not as an attachment: an iPhone would only save the file instead of asking whether to add the match.
                response.Headers.ContentDisposition = $"inline; filename=\"canliskor-{id}.ics\"";
                return TypedResults.Text(file, "text/calendar", Encoding.UTF8);
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("Match details are temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Matches");

        // Possible line-ups for a match that hasn't announced its own: each team as it started its last match.
        app.MapGet("/api/leagues/{code}/matches/{id:regex(^[0-9]{{1,15}}$)}/expected-lineups", async Task<Results<Ok<ExpectedLineupsResponse>, NotFound, ProblemHttpResult>> (
            string code, string id, ExpectedLineupService lineups, CancellationToken ct) =>
        {
            try
            {
                return await lineups.GetAsync(code, id, ct) is { } expected
                    ? TypedResults.Ok(expected.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The line-ups are temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Matches");

        // Shots and corners with their minutes, places and expected goals. Apart from the match's detail, which goes to
        // every open page every few seconds.
        app.MapGet("/api/leagues/{code}/matches/{id:regex(^[0-9]{{1,15}}$)}/analysis", async Task<Results<Ok<MatchAnalysisResponse>, NotFound, ProblemHttpResult>> (
            string code, string id, MatchAnalysisService analyses, CancellationToken ct) =>
        {
            try
            {
                return await analyses.GetAsync(code, id, ct) is { } analysis
                    ? TypedResults.Ok(analysis.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The analysis is temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Matches");

        // Both teams' season before the match.
        app.MapGet("/api/leagues/{code}/matches/{id:regex(^[0-9]{{1,15}}$)}/comparison", async Task<Results<Ok<TeamComparisonResponse>, NotFound, ProblemHttpResult>> (
            string code, string id, MatchAnalysisService analyses, CancellationToken ct) =>
        {
            try
            {
                var (found, comparison) = await analyses.CompareAsync(code, id, ct);
                return found ? TypedResults.Ok(comparison.ToResponse()) : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The comparison is temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Matches");

        // Followed leagues with their names, in display order.
        app.MapGet("/api/competitions", async (LeagueInfoService leagues, CancellationToken ct) =>
            (await leagues.GetLeaguesAsync(ct)).Select(l => new LeagueResponse(l.Code, l.Name)).ToList())
            .RequireRateLimiting(RateLimits.Read)
            .WithTags("Leagues");

        // Teams of the followed leagues by name: ?q=gala. Fewer than two characters (or overly long input) finds nothing.
        app.MapGet("/api/teams/search", async (string? q, LeagueInfoService leagues, CancellationToken ct) =>
            q is { Length: > 100 }
                ? []
                : (await leagues.SearchTeamsAsync(q, ct)).Select(r => r.ToResponse()).ToList())
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Teams");

        // The league table. Competitions without one (friendlies) answer with no groups.
        app.MapGet("/api/leagues/{code}/standings", async Task<Results<Ok<StandingsResponse>, NotFound, ProblemHttpResult>> (
            string code, LeagueInfoService leagues, CancellationToken ct) =>
        {
            try
            {
                return await leagues.GetStandingsAsync(code, ct) is { } standings
                    ? TypedResults.Ok(standings.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The standings are temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Leagues");

        // The same with the matches in play as they stand. No content if there is nothing to add to the official table.
        app.MapGet("/api/leagues/{code}/standings/live", async Task<Results<Ok<LiveStandingsResponse>, NoContent, ProblemHttpResult>> (
            string code, LeagueInfoService leagues, CancellationToken ct) =>
        {
            try
            {
                return await leagues.GetLiveStandingsAsync(code, ct) is { } live
                    ? TypedResults.Ok(live.ToResponse())
                    : TypedResults.NoContent();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The live table is temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Leagues");

        // The same teams by the season's results: at home, away and lately.
        app.MapGet("/api/leagues/{code}/standings/form", async Task<Results<Ok<LeagueFormResponse>, NotFound, ProblemHttpResult>> (
            string code, LeagueInfoService leagues, CancellationToken ct) =>
        {
            try
            {
                return await leagues.GetFormAsync(code, ct) is { } form
                    ? TypedResults.Ok(form.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The teams' form is temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Leagues");

        // Top scorers and top assisters for the competition's current season.
        app.MapGet("/api/leagues/{code}/leaders", async Task<Results<Ok<LeagueLeadersResponse>, NotFound, ProblemHttpResult>> (
            string code, LeagueInfoService leagues, CancellationToken ct) =>
        {
            try
            {
                return await leagues.GetLeadersAsync(code, ct) is { } leaders
                    ? TypedResults.Ok(leaders.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The leaders are temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Leagues");

        // Further leaderboards, two at a time: per 90 minutes, shots, passes and saves, cards and fouls.
        app.MapGet("/api/leagues/{code}/leaders/{group:regex(^(rates|shooting|play|discipline)$)}", async Task<Results<Ok<LeaderBoardsResponse>, NotFound, ProblemHttpResult>> (
            string code, string group, PlayerStatsService players, CancellationToken ct) =>
        {
            try
            {
                return await players.GetBoardsAsync(code, Enum.Parse<BoardGroup>(group, ignoreCase: true), ct) is { } boards
                    ? TypedResults.Ok(boards.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The leaders are temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Leagues");

        // The league's matches still to be played, this month and next.
        app.MapGet("/api/leagues/{code}/fixtures", async Task<Results<Ok<LeagueFixturesResponse>, NotFound, ProblemHttpResult>> (
            string code, LeagueInfoService leagues, CancellationToken ct) =>
        {
            try
            {
                return await leagues.GetFixturesAsync(code, ct) is { } fixtures
                    ? TypedResults.Ok(fixtures.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The fixtures are temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Leagues");

        // The league's whole season: results, matches in play and fixtures, in kickoff order.
        app.MapGet("/api/leagues/{code}/season", async Task<Results<Ok<LeagueFixturesResponse>, NotFound, ProblemHttpResult>> (
            string code, LeagueInfoService leagues, CancellationToken ct) =>
        {
            try
            {
                return await leagues.GetSeasonAsync(code, ct) is { } season
                    ? TypedResults.Ok(season.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The season's matches are temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Leagues");

        // A team: its results and every coming fixture, in all competitions it plays in.
        app.MapGet("/api/leagues/{code}/teams/{teamId:regex(^[0-9]{{1,15}}$)}", async Task<Results<Ok<TeamProfileResponse>, NotFound, ProblemHttpResult>> (
            string code, string teamId, LeagueInfoService leagues, CancellationToken ct) =>
        {
            try
            {
                return await leagues.GetTeamAsync(code, teamId, ct) is { } team
                    ? TypedResults.Ok(team.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The team is temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Teams");

        // A team's squad for the current season. Same rules as match details: numeric ids, followed leagues only.
        app.MapGet("/api/leagues/{code}/teams/{teamId:regex(^[0-9]{{1,15}}$)}/squad", async Task<Results<Ok<SquadResponse>, NotFound, ProblemHttpResult>> (
            string code, string teamId, SquadService squads, CancellationToken ct) =>
        {
            try
            {
                return await squads.GetAsync(code, teamId, ct) is { } snapshot
                    ? TypedResults.Ok(snapshot.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The squad is temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Teams");

        // A player: who they are and their season in every competition. Numeric ids, followed leagues only.
        app.MapGet("/api/leagues/{code}/players/{playerId:regex(^[0-9]{{1,15}}$)}", async Task<Results<Ok<PlayerProfileResponse>, NotFound, ProblemHttpResult>> (
            string code, string playerId, LeagueInfoService leagues, CancellationToken ct) =>
        {
            try
            {
                return await leagues.GetPlayerAsync(code, playerId, ct) is { } player
                    ? TypedResults.Ok(player.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The player is temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Players");

        // A player's season in this competition with the minutes it took, and the latest matches.
        app.MapGet("/api/leagues/{code}/players/{playerId:regex(^[0-9]{{1,15}}$)}/form", async Task<Results<Ok<PlayerFormResponse>, NotFound, ProblemHttpResult>> (
            string code, string playerId, PlayerStatsService players, CancellationToken ct) =>
        {
            try
            {
                return await players.GetFormAsync(code, playerId, ct) is { } form
                    ? TypedResults.Ok(form.ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("The player's form is temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(RateLimits.OnDemand)
            .WithTags("Players");

        // Who the players somebody follows are, and where they play now. A POST, as it's nobody's business whom somebody
        // follows, and addresses end up in logs.
        app.MapPost("/api/players", async Task<Results<Ok<PlayersResponse>, ValidationProblem>> (
            PlayersRequest request, LeagueInfoService leagues, PlayerRatings ratings, CancellationToken ct) =>
        {
            var wanted = request.Players ?? [];
            if (wanted.Count > MaxPlayers || !wanted.All(player => player is { PlayerId: { Length: > 0 and <= 15 } id, LeagueCode: not null } && id.All(char.IsAsciiDigit)))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["players"] = [$"At most {MaxPlayers} players with a numeric id and a league."] });
            }

            var found = await leagues.FindPlayersAsync([.. wanted.Select(player => (player!.LeagueCode!, player.PlayerId!))], PlayersPatience, ct);
            return TypedResults.Ok(new PlayersResponse(
                [.. found.Values.Select(player => new PlayerSummaryResponse(player.Id, player.Name, player.Jersey, player.Position, player.Team?.ToResponse()))],
                ratings.AreOn));
        })
            .RequireRateLimiting(RateLimits.Players)
            .WithMaxRequestBodySize(4 * 1024)
            .WithTags("Players");

        return app;
    }
}
