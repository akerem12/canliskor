using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Caching;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Polling;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Services;

/// <summary>
/// Adds the player ratings to a match on its way to a page, the last step before it is sent. A match has them from one
/// source: somebody else's (<see cref="IMatchRatings"/>) if there are any, and players missing there stay without.
/// Otherwise our own, if switched on. With both switched off a match passes through unchanged.
/// </summary>
/// <param name="others">Null if no such source is switched on.</param>
public sealed class PlayerRatings(IOptions<PlayerRatingOptions> options, TimeProvider timeProvider, IMatchRatings? others = null)
{
    /// <summary>A match that kicked off so long ago is over for about an hour, and its numbers have been corrected.</summary>
    public static readonly TimeSpan SettledAfter = TimeSpan.FromHours(3);

    private static readonly TimeSpan KeepHistory = TimeSpan.FromDays(1);
    private const int MostMatches = 64;

    private readonly Lock _lock = new();
    private readonly ExpiringMap<(string LeagueCode, string MatchId), OwnHistory> _histories = new(MostMatches, timeProvider);

    /// <summary>Whether there are ratings at all.</summary>
    public bool AreOn => others is not null || AreOwnOn;

    public bool AreOwnOn => options.Value.Own;

    /// <summary>Somebody else's for this match, if there are any; they go first.</summary>
    public MatchRatings? Given(Match match) => others?.Get(match.LeagueCode, match.Id);

    public MatchDetailSnapshot AddTo(MatchDetailSnapshot snapshot)
    {
        var detail = snapshot.Detail;
        if (detail.Lineups is not { } lineups)
        {
            return snapshot;
        }

        if (Given(detail.Match) is { } given)
        {
            detail = detail with { Lineups = new MatchLineups(WithStats(lineups.Home, given), WithStats(lineups.Away, given)) };
            return snapshot with { Detail = detail with { Ratings = given with { BestPlayerId = BestPlayer.Of(detail, given.ByPlayer) } } };
        }

        return options.Value.Own && Own(snapshot, lineups) is { } own ? snapshot with { Detail = detail with { Ratings = own } } : snapshot;
    }

    /// <summary>For a player whose match we know only in outline, the numbers that came along with the rating.</summary>
    private static TeamLineup WithStats(TeamLineup lineup, MatchRatings ratings)
    {
        LineupPlayer Add(LineupPlayer player) =>
            player.Stats.TotalPasses is null && ratings.ByPlayer.GetValueOrDefault(player.Id)?.Stats is { } stats
                ? player with { Stats = stats.WithCountsOf(player.Stats), StatsFrom = ratings.Source }
                : player;

        return lineup with
        {
            Rows = [.. lineup.Rows.Select(row => (IReadOnlyList<LineupPlayer>)[.. row.Select(Add)])],
            Bench = [.. lineup.Bench.Select(Add)],
        };
    }

    private MatchRatings? Own(MatchDetailSnapshot snapshot, MatchLineups lineups)
    {
        var (match, events) = (snapshot.Detail.Match, snapshot.Detail.Events);
        int Count(MatchEventType type, string playerId) => events.Count(e => e.Type == type && e.PlayerId == playerId);

        var ratings = new Dictionary<string, PlayerRating>(StringComparer.Ordinal);
        foreach (var player in lineups.All())
        {
            if (CanliSkorRating.Rate(player, Count(MatchEventType.PenaltyGoal, player.Id), Count(MatchEventType.PenaltyMissed, player.Id)) is { } rating)
            {
                ratings[player.Id] = rating;
            }
        }

        if (ratings.Count == 0)
        {
            return null;
        }

        var history = Remember(match, snapshot.FetchedAtUtc, ratings);
        foreach (var (id, rating) in ratings.Where(entry => entry.Value.Value is not null).ToList())
        {
            ratings[id] = rating with { History = history?.GetValueOrDefault(id) ?? [] };
        }

        var isFinal = match.Status == MatchStatus.Finished && snapshot.FetchedAtUtc - match.KickoffUtc >= SettledAfter;
        return new MatchRatings(
            match.LeagueCode, match.Id, RatingSource.CanliSkor, snapshot.FetchedAtUtc, isFinal, ratings, BestPlayer.Of(snapshot.Detail, ratings));
    }

    /// <summary>
    /// Only matches in play make history, and only while somebody looks at them: nothing is worked out for nobody. It
    /// is in memory alone, so it starts anew after a restart.
    /// </summary>
    private Dictionary<string, IReadOnlyList<RatingPoint>>? Remember(Match match, DateTimeOffset fetchedAtUtc, Dictionary<string, PlayerRating> ratings)
    {
        var key = (match.LeagueCode, match.Id);
        lock (_lock)
        {
            _histories.TryGet(key, out var before);
            if (PlayingTime.MinuteOf(match) is not { } minute || (before is null && !match.Status.IsInPlay()))
            {
                return null;
            }

            // A page still busy with older numbers mustn't put them behind the newer ones.
            if (before?.UpToUtc > fetchedAtUtc)
            {
                return before.ByPlayer;
            }

            var now = new Dictionary<string, IReadOnlyList<RatingPoint>>(before?.ByPlayer ?? [], StringComparer.Ordinal);
            foreach (var (id, rating) in ratings)
            {
                if (rating.Value is { } value)
                {
                    now[id] = RatingHistory.Add(now.GetValueOrDefault(id) ?? [], minute, value);
                }
            }

            _histories.Set(key, new OwnHistory(fetchedAtUtc, now), KeepHistory);
            return now;
        }
    }

    private sealed record OwnHistory(DateTimeOffset UpToUtc, Dictionary<string, IReadOnlyList<RatingPoint>> ByPlayer);
}
