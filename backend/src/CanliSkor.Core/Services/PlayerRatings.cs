using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Caching;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Polling;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Services;

/// <summary>
/// Adds the player ratings to a match on its way to a page, the last step before it is sent. A match has them from one
/// source, never from two, and players missing there stay without:
/// <list type="number">
/// <item>Somebody else's (<see cref="IMatchRatings"/>), if most of those who played are rated and, while in play, lately.</item>
/// <item>Otherwise our own, if switched on and anybody is known well enough for one. It uses the statistics that came
/// along with somebody else's where the match itself has none.</item>
/// <item>Otherwise whatever there is of the others', or only what the players' goals and cards would count.</item>
/// </list>
/// A match that has begun and has nobody with a rating says why. With both switched off it passes through unchanged.
/// </summary>
/// <param name="others">Null if no such source is switched on.</param>
public sealed class PlayerRatings(IOptions<PlayerRatingOptions> options, TimeProvider timeProvider, IMatchRatings? others = null)
{
    /// <summary>A match that kicked off so long ago is over for about an hour, and its numbers have been corrected.</summary>
    public static readonly TimeSpan SettledAfter = TimeSpan.FromHours(3);

    /// <summary>Of a match in play, somebody else's ratings older than that are behind it: the requests for it have run out.</summary>
    public static readonly TimeSpan OutdatedAfter = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan KeepHistory = TimeSpan.FromDays(1);
    private const int MostMatches = 64;

    private readonly Lock _lock = new();
    private readonly ExpiringMap<(string LeagueCode, string MatchId), OwnHistory> _histories = new(MostMatches, timeProvider);

    /// <summary>Whether there are ratings at all.</summary>
    public bool AreOn => others is not null || AreOwnOn;

    public bool AreOwnOn => options.Value.Own;

    /// <summary>Somebody else's for this match, if they are good enough to go first.</summary>
    public MatchRatings? Given(Match match) =>
        others?.Get(match.LeagueCode, match.Id) is { HasAny: true, IsThin: false } given
        && (!match.Status.IsInPlay() || timeProvider.GetUtcNow() - given.UpdatedAtUtc < OutdatedAfter)
            ? given
            : null;

    /// <param name="isLoading">Whether the players' statistics are still on their way.</param>
    public MatchDetailSnapshot AddTo(MatchDetailSnapshot snapshot, bool isLoading = false)
    {
        var detail = snapshot.Detail;
        if (!AreOn || detail.Lineups is not { } lineups)
        {
            return snapshot;
        }

        var found = others?.Get(detail.Match.LeagueCode, detail.Match.Id);
        if (found is not null)
        {
            detail = detail with { Lineups = lineups = new MatchLineups(WithStats(lineups.Home, found), WithStats(lineups.Away, found)) };
        }

        var ratings = Given(detail.Match);
        if (ratings is null)
        {
            var own = AreOwnOn ? Own(detail, snapshot.FetchedAtUtc, lineups) : null;
            ratings = own is not { HasAny: true } && found is { HasAny: true } ? found : own;
        }

        return snapshot with
        {
            Detail = detail with
            {
                Ratings = ratings is { HasAny: true } ? ratings with { BestPlayerId = BestPlayer.Of(detail, ratings.ByPlayer) } : ratings,
                NoRatings = ratings is { HasAny: true } ? null : WhyNone(detail.Match, isLoading),
            },
        };
    }

    private static NoRatingsReason? WhyNone(Match match, bool isLoading) => match.Status switch
    {
        _ when !match.Status.IsInPlay() && match.Status != MatchStatus.Finished => null,
        _ when PlayingTime.MinuteOf(match) < CanliSkorRating.FewestMinutes => NoRatingsReason.TooEarly,
        _ => isLoading ? NoRatingsReason.Loading : NoRatingsReason.NoStatistics,
    };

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

    private MatchRatings? Own(MatchDetail detail, DateTimeOffset fetchedAtUtc, MatchLineups lineups)
    {
        var (match, events) = (detail.Match, detail.Events);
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

        var history = Remember(match, fetchedAtUtc, ratings);
        foreach (var (id, rating) in ratings.Where(entry => entry.Value.Value is not null).ToList())
        {
            ratings[id] = rating with { History = history?.GetValueOrDefault(id) ?? [] };
        }

        var isFinal = match.Status == MatchStatus.Finished && fetchedAtUtc - match.KickoffUtc >= SettledAfter;
        return new MatchRatings(match.LeagueCode, match.Id, RatingSource.CanliSkor, fetchedAtUtc, isFinal, ratings);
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
