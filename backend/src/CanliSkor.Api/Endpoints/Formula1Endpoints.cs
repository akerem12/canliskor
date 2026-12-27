using CanliSkor.Api.Contracts;
using CanliSkor.Api.Security;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Services;

namespace CanliSkor.Api.Endpoints;

public static class Formula1Endpoints
{
    public static IEndpointRouteBuilder MapFormula1Endpoints(this IEndpointRouteBuilder app)
    {
        // Any of these may ask the source, hence the limit on all of them.
        var f1 = app.MapGroup("/api/f1").RequireRateLimiting(RateLimits.OnDemand).WithTags("Formula 1");

        // Every season since 1950, newest first.
        f1.MapGet("/seasons", (Formula1Service formula1, CancellationToken ct) =>
            AnswerAsync(async () => (await formula1.GetSeasonsAsync(ct)).ToResponse()));

        // The season's races, with the winners of those already run.
        f1.MapGet("/seasons/{season:int}/races", (int season, Formula1Service formula1, CancellationToken ct) =>
            AnswerAsync(async () => (await formula1.GetCalendarAsync(season, ct))?.ToResponse(season)));

        // One race: its weekend's sessions, and the result once there is one.
        f1.MapGet("/seasons/{season:int}/races/{round:int}", (int season, int round, Formula1Service formula1, CancellationToken ct) =>
            AnswerAsync(async () => (await formula1.GetRaceAsync(season, round, ct))?.ToResponse()));

        // The same for the weekend's sprint. 404 for a race without one.
        f1.MapGet("/seasons/{season:int}/races/{round:int}/sprint", (int season, int round, Formula1Service formula1, CancellationToken ct) =>
            AnswerAsync(async () => (await formula1.GetSprintAsync(season, round, ct))?.ToResponse()));

        f1.MapGet("/seasons/{season:int}/standings/drivers", (int season, Formula1Service formula1, CancellationToken ct) =>
            AnswerAsync(async () => (await formula1.GetDriverStandingsAsync(season, ct))?.ToResponse(season)));

        // No rows before 1958, when this championship began.
        f1.MapGet("/seasons/{season:int}/standings/constructors", (int season, Formula1Service formula1, CancellationToken ct) =>
            AnswerAsync(async () => (await formula1.GetConstructorStandingsAsync(season, ct))?.ToResponse(season)));

        // Pictures come apart from the standings, which are shown without waiting for them.
        f1.MapGet("/seasons/{season:int}/pictures/drivers", (int season, Formula1Service formula1, CancellationToken ct) =>
            AnswerAsync(async () => (await formula1.GetDriverPicturesAsync(season, ct))?.ToResponse()));

        f1.MapGet("/seasons/{season:int}/pictures/constructors", (int season, Formula1Service formula1, CancellationToken ct) =>
            AnswerAsync(async () => (await formula1.GetConstructorPicturesAsync(season, ct))?.ToResponse()));

        // Profiles, with the statistics of the whole career.
        f1.MapGet("/drivers/{id}", (string id, Formula1Service formula1, CancellationToken ct) =>
            AnswerAsync(async () => (await formula1.GetDriverAsync(id, ct))?.ToResponse()));

        f1.MapGet("/constructors/{id}", (string id, Formula1Service formula1, CancellationToken ct) =>
            AnswerAsync(async () => (await formula1.GetConstructorAsync(id, ct))?.ToResponse()));

        return app;
    }

    private static async Task<IResult> AnswerAsync<T>(Func<Task<T?>> load)
        where T : class
    {
        try
        {
            return await load() is { } answer ? TypedResults.Ok(answer) : TypedResults.NotFound();
        }
        catch (Formula1DataProviderException)
        {
            return TypedResults.Problem("The Formula 1 data is temporarily unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
