using CanliSkor.Core.Domain;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Services;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CanliSkor.Api.Endpoints;

/// <param name="Status">"ready", or "starting" while the first scores are on their way.</param>
/// <param name="Scores">How much of today's list is there.</param>
/// <param name="MissingLeagues">How many leagues are not.</param>
/// <param name="Notifications">Whether the stored subscribers are back, so that notifications go out.</param>
public sealed record ReadinessResponse(string Status, DayCompleteness Scores, int MissingLeagues, bool Notifications);

/// <summary>
/// Two questions that are easily mixed up. "/health": is the process alive? Asked by Render, which restarts the
/// service if it isn't; so it is answered at once, whatever a source or the database is doing. "/health/ready": is there
/// anything to show yet? For people and tools watching a start. Both are answered from memory: neither may wake
/// the database, whose free hours count.
/// </summary>
public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health");

        app.MapGet("/health/ready", async Task<Results<Ok<ReadinessResponse>, JsonHttpResult<ReadinessResponse>>> (
            MatchQueryService queries, PushSubscriberRegistry subscribers, HttpResponse response, CancellationToken ct) =>
        {
            var today = await queries.GetDayAsync(cancellationToken: ct);
            var isReady = today.Completeness != DayCompleteness.Loading;
            var state = new ReadinessResponse(isReady ? "ready" : "starting", today.Completeness, today.MissingLeagues.Count, subscribers.IsLoaded);
            response.Headers.CacheControl = "no-store";
            return isReady ? TypedResults.Ok(state) : TypedResults.Json(state, statusCode: StatusCodes.Status503ServiceUnavailable);
        })
            .WithTags("Health");

        return app;
    }
}
