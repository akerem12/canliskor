using CanliSkor.Api.Contracts;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Options;
using CanliSkor.Core.Services;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace CanliSkor.Api.Endpoints;

public static class LeagueEndpoints
{
    public static IEndpointRouteBuilder MapLeagueEndpoints(this IEndpointRouteBuilder app)
    {
        // Followed league codes, in display order. Clients use them to subscribe to the hub
        // before loading matches, so no update can slip through between the two.
        app.MapGet("/api/leagues", (IOptionsMonitor<FootballOptions> options) => options.CurrentValue.Leagues)
            .WithTags("Leagues");

        // Events and statistics of one match. ESPN match ids are numeric; anything else is a 404 without a provider call.
        app.MapGet("/api/leagues/{code}/matches/{id:regex(^[0-9]{{1,15}}$)}", async Task<Results<Ok<MatchDetailResponse>, NotFound, ProblemHttpResult>> (
            string code, string id, MatchDetailService details, IMatchDetailEnricher enricher, CancellationToken ct) =>
        {
            try
            {
                return await details.GetAsync(code, id, ct) is { } snapshot
                    ? TypedResults.Ok((snapshot with { Detail = await enricher.EnrichAsync(snapshot.Detail, ct) }).ToResponse())
                    : TypedResults.NotFound();
            }
            catch (FootballDataProviderException)
            {
                return TypedResults.Problem("Match details are temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
            .RequireRateLimiting(ApiHardening.OnDemandRateLimitPolicy)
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
            .RequireRateLimiting(ApiHardening.OnDemandRateLimitPolicy)
            .WithTags("Matches");

        // Followed leagues with their names, in display order.
        app.MapGet("/api/competitions", async (LeagueInfoService leagues, CancellationToken ct) =>
            (await leagues.GetLeaguesAsync(ct)).Select(l => new LeagueResponse(l.Code, l.Name)).ToList())
            .WithTags("Leagues");

        // Teams of the followed leagues by name: ?q=gala. Fewer than two characters (or overly long input) finds nothing.
        app.MapGet("/api/teams/search", async (string? q, LeagueInfoService leagues, CancellationToken ct) =>
            q is { Length: > 100 }
                ? []
                : (await leagues.SearchTeamsAsync(q, ct)).Select(r => r.ToResponse()).ToList())
            .RequireRateLimiting(ApiHardening.OnDemandRateLimitPolicy)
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
            .RequireRateLimiting(ApiHardening.OnDemandRateLimitPolicy)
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
            .RequireRateLimiting(ApiHardening.OnDemandRateLimitPolicy)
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
            .RequireRateLimiting(ApiHardening.OnDemandRateLimitPolicy)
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
            .RequireRateLimiting(ApiHardening.OnDemandRateLimitPolicy)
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
            .RequireRateLimiting(ApiHardening.OnDemandRateLimitPolicy)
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
            .RequireRateLimiting(ApiHardening.OnDemandRateLimitPolicy)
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
            .RequireRateLimiting(ApiHardening.OnDemandRateLimitPolicy)
            .WithTags("Players");

        return app;
    }
}
