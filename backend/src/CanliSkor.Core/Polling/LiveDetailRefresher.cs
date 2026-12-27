using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Core.Polling;

/// <summary>
/// Part of a polling round: reloads the detail of every match that is in play and has viewers, and pushes it to
/// them. The scoreboard only tells score and status, so this is what brings cards, substitutions and statistics
/// to an open match page without the page asking.
/// </summary>
public sealed partial class LiveDetailRefresher(
    MatchViewerRegistry viewers,
    MatchDetailService details,
    IMatchDetailEnricher enricher,
    IMatchStore store,
    IMatchUpdatePublisher publisher,
    PollSchedule schedule,
    ILogger<LiveDetailRefresher> logger)
{
    /// <summary>Fewer than <see cref="OnDemandFetchGate"/> lets through, so visitors' pages always get a turn.</summary>
    private const int MaxParallelRefreshes = 3;

    /// <param name="knownMatches">The matches of the scoreboards just polled.</param>
    public Task RefreshAsync(IReadOnlyCollection<Match> knownMatches, CancellationToken cancellationToken)
    {
        // Before kickoff and after full time nothing changes from poll to poll.
        var inPlay = knownMatches.Where(m => m.Status.IsInPlay()).Select(m => (m.LeagueCode, m.Id)).ToHashSet();
        return Parallel.ForEachAsync(
            viewers.Watched().Where(inPlay.Contains),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelRefreshes, CancellationToken = cancellationToken },
            async (match, ct) => await RefreshAsync(match.LeagueCode, match.MatchId, ct));
    }

    /// <summary>Best effort, like the score push: a failure for one match must not fail the poll or the other matches.</summary>
    private async Task RefreshAsync(string leagueCode, string matchId, CancellationToken cancellationToken)
    {
        // Still on its way since an earlier round.
        var work = $"detail:{leagueCode}:{matchId}";
        if (!schedule.TryBegin(work))
        {
            return;
        }

        try
        {
            var before = await store.GetDetailAsync(leagueCode, matchId, cancellationToken);
            var snapshot = await details.RefreshAsync(leagueCode, matchId, cancellationToken);

            // The same snapshot again means nothing new was loaded (just refreshed, or the provider failed).
            if (snapshot is not null && !ReferenceEquals(snapshot, before))
            {
                await publisher.PublishDetailAsync(snapshot with { Detail = enricher.AddKnown(snapshot.Detail) }, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogRefreshFailed(ex, leagueCode, matchId);
        }
        finally
        {
            schedule.End(work);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refreshing the detail of watched match {MatchId} ({LeagueCode}) failed")]
    private partial void LogRefreshFailed(Exception exception, string leagueCode, string matchId);
}
