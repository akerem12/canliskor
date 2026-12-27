using CanliSkor.Api.Contracts;
using CanliSkor.Api.Security;
using CanliSkor.Core.Services;
using CanliSkor.Core.Time;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CanliSkor.Api.Endpoints;

/// <summary>The teams and leagues whose matches are wanted in one list. In the body, so nobody's favourites end up in a log of addresses.</summary>
public sealed record MatchFeedRequest(IReadOnlyList<MatchFeedTeam?>? Teams, IReadOnlyList<string?>? Leagues);

/// <param name="LeagueCode">A followed league the team was found in.</param>
public sealed record MatchFeedTeam(string? LeagueCode, string? TeamId);

public static class MatchEndpoints
{
    /// <summary>As many as an account can have (<see cref="Core.Accounts.AccountOptions"/>).</summary>
    public const int MaxFeedTeams = 200;

    public const int MaxFeedLeagues = 50;

    public static IEndpointRouteBuilder MapMatchEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/matches").WithTags("Matches");

        // ?date=2026-10-09 (Istanbul date) to browse other days; omitted means today.
        group.MapGet("/", async Task<Results<Ok<MatchDayResponse>, StatusCodeHttpResult, ValidationProblem>> (
            DateOnly? date, HttpContext context, MatchQueryService queries, TimeProvider timeProvider, CancellationToken ct) =>
        {
            var day = date ?? IstanbulTime.Today(timeProvider);
            if (!queries.IsBrowsable(day))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["date"] = [$"Only dates within {MatchQueryService.MaxDaysAway} days of today are available."],
                });
            }

            try
            {
                var matches = await queries.GetDayAsync(day, ct);

                // Browsers keep the answer but ask every time whether it is still good. Most of the day it is, and then
                // nothing has to be written, compressed and sent again.
                var etag = $"W/\"{matches.Version}\"";
                context.Response.Headers.ETag = etag;
                context.Response.Headers.CacheControl = "private, no-cache";
                return context.Request.Headers.IfNoneMatch.Contains(etag)
                    ? TypedResults.StatusCode(StatusCodes.Status304NotModified)
                    : TypedResults.Ok(matches.ToResponse());
            }
            catch (ArgumentOutOfRangeException)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["date"] = [$"Only dates within {MatchQueryService.MaxDaysAway} days of today are available."],
                });
            }
        })
            .RequireRateLimiting(RateLimits.MatchDay);

        group.MapGet("/live", async (HttpResponse response, MatchQueryService queries, CancellationToken ct) =>
        {
            response.Headers.CacheControl = "no-store";
            return (await queries.GetLiveAsync(ct)).Select(s => s.ToResponse()).ToList();
        })
            .RequireRateLimiting(RateLimits.Read);

        group.MapPost("/feed", async Task<Results<Ok<MatchFeedResponse>, ValidationProblem>> (
            MatchFeedRequest request, MatchFeedService feeds, CancellationToken ct) =>
        {
            var teams = request.Teams ?? [];
            var leagues = request.Leagues ?? [];
            if (teams.Count > MaxFeedTeams || teams.Any(team => !IsCode(team?.LeagueCode) || !IsTeamId(team?.TeamId)))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["teams"] = [$"At most {MaxFeedTeams}, each with a leagueCode and a numeric teamId."] });
            }

            if (leagues.Count > MaxFeedLeagues || !leagues.All(IsCode))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["leagues"] = [$"At most {MaxFeedLeagues} league codes."] });
            }

            var feed = await feeds.GetAsync([.. teams.Select(team => (team!.LeagueCode!, team.TeamId!))], [.. leagues.Select(code => code!)], ct);
            return TypedResults.Ok(feed.ToResponse());
        })
            .RequireRateLimiting(RateLimits.OnDemand);

        return app;
    }

    // Only the shape: which leagues there are is for the services to know.
    private static bool IsCode(string? code) => code is { Length: > 0 and <= 50 };

    private static bool IsTeamId(string? id) => id is { Length: > 0 and <= 15 } && id.All(char.IsAsciiDigit);
}
