using System.Security.Cryptography;
using System.Text.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Core.Polling;

/// <summary>
/// Part of a polling round: reloads the detail of every match that is in play and has viewers, and pushes it to
/// them. The scoreboard only tells score and status, so this is what brings cards, substitutions and statistics
/// to an open match page without the page asking. For a few hours after the final whistle the page still gets what
/// changes: corrections, and statistics and ratings that come late.
/// </summary>
public sealed partial class LiveDetailRefresher(
    MatchViewerRegistry viewers,
    MatchDetailService details,
    MatchCompletion completion,
    IMatchUpdatePublisher publisher,
    PollSchedule schedule,
    TimeProvider timeProvider,
    ILogger<LiveDetailRefresher> logger)
{
    /// <summary>Counted from the kickoff: an hour after the numbers of a match have settled.</summary>
    public static readonly TimeSpan FollowFor = PlayerRatings.SettledAfter + TimeSpan.FromHours(1);

    /// <summary>Fewer than <see cref="OnDemandFetchGate"/> lets through, so visitors' pages always get a turn.</summary>
    private const int MaxParallelRefreshes = 3;

    /// <param name="knownMatches">The matches of the scoreboards just polled.</param>
    public Task RefreshAsync(IReadOnlyCollection<Match> knownMatches, CancellationToken cancellationToken)
    {
        // Before kickoff nothing changes from poll to poll.
        var now = timeProvider.GetUtcNow();
        var statuses = new Dictionary<(string LeagueCode, string MatchId), MatchStatus>();
        foreach (var match in knownMatches)
        {
            if (match.Status.IsInPlay() || (match.Status == MatchStatus.Finished && now - match.KickoffUtc < FollowFor))
            {
                statuses[(match.LeagueCode, match.Id)] = match.Status;
            }
        }

        return Parallel.ForEachAsync(
            viewers.Watched().Where(statuses.ContainsKey),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelRefreshes, CancellationToken = cancellationToken },
            async (match, ct) => await RefreshAsync(match.LeagueCode, match.MatchId, statuses[match].IsInPlay(), ct));
    }

    /// <summary>Best effort, like the score push: a failure for one match must not fail the poll or the other matches.</summary>
    private async Task RefreshAsync(string leagueCode, string matchId, bool isInPlay, CancellationToken cancellationToken)
    {
        // Still on its way since an earlier round.
        var work = $"detail:{leagueCode}:{matchId}";
        if (!schedule.TryBegin(work))
        {
            return;
        }

        try
        {
            // Of a match that is over the cached one will do, as long as it is good for a page being opened.
            var load = isInPlay ? details.RefreshAsync(leagueCode, matchId, cancellationToken) : details.GetAsync(leagueCode, matchId, cancellationToken);
            if (await load is not { } snapshot)
            {
                return;
            }

            var complete = completion.CompleteWithKnown(snapshot);
            if (viewers.IsNews(leagueCode, matchId, complete.FetchedAtUtc, ContentOf(complete.Detail)))
            {
                await publisher.PublishDetailAsync(complete, cancellationToken);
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

    /// <summary>All there is to see in a detail, whenever it was loaded and the ratings in it were worked out.</summary>
    private static string ContentOf(MatchDetail detail) => Convert.ToBase64String(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(detail with { Ratings = detail.Ratings is { } given ? given with { UpdatedAtUtc = default } : null })));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refreshing the detail of watched match {MatchId} ({LeagueCode}) failed")]
    private partial void LogRefreshFailed(Exception exception, string leagueCode, string matchId);
}
