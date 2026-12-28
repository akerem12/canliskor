using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Caching;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Polling;
using CanliSkor.Core.Services;
using CanliSkor.Core.Time;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CanliSkor.Infrastructure.ApiFootball;

/// <summary>
/// Keeps the player ratings of the matches somebody is looking at. A hundred requests a day have to do, so:
/// <list type="bullet">
/// <item>Only matches in play whose page is open are asked about, each once for everybody, in a steady rhythm.</item>
/// <item>The rhythm slows down if the day's requests wouldn't last until the end of those matches.</item>
/// <item>A match once followed is looked at twice more after it is over, when the ratings settle. The requests for that
/// are kept aside from the beginning.</item>
/// <item>A match somebody only waits for the final ratings of, as they follow one of its players
/// (<see cref="AwaitedRatings"/>), costs those two requests and nothing while it is on.</item>
/// <item>When nothing is left, the ratings stay as they are. Nothing else notices.</item>
/// </list>
/// Everything is in memory. After a restart the matches in play are found again and the count is asked for.
/// </summary>
internal sealed partial class ApiFootballRatings(
    ApiFootballClient client,
    ApiFootballQuota quota,
    MatchViewerRegistry viewers,
    AwaitedRatings awaited,
    IMatchStore store,
    IOptions<ApiFootballOptions> options,
    TimeProvider timeProvider,
    ILogger<ApiFootballRatings> logger) : IMatchRatings, IDisposable
{
    /// <summary>In the first minutes there is nothing to rate.</summary>
    public static readonly TimeSpan FirstLook = TimeSpan.FromMinutes(10);

    /// <summary>When a match that is over is looked at again.</summary>
    public static readonly IReadOnlyList<TimeSpan> FinalLooks = [TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(60)];

    /// <summary>A final look held back until then isn't made any more.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(3);

    /// <summary>How long to wait before the list of matches is asked for once more.</summary>
    public static readonly TimeSpan BetweenSearches = TimeSpan.FromMinutes(10);

    /// <summary>A match not found in so many lists isn't there, or can't be told for certain.</summary>
    public const int MostSearches = 4;

    /// <summary>From kickoff to the final whistle, the break and added time included.</summary>
    private static readonly TimeSpan MatchLength = TimeSpan.FromMinutes(115);

    /// <summary>For the match somebody opens the next day.</summary>
    private static readonly TimeSpan KeepRatings = TimeSpan.FromDays(2);

    private const int MostMatches = 64;

    private readonly SemaphoreSlim _oneRound = new(1, 1);
    private readonly Dictionary<(string LeagueCode, string MatchId), Followed> _followed = [];
    private readonly ExpiringMap<(string LeagueCode, string MatchId), MatchRatings> _ratings = new(MostMatches, timeProvider);
    private readonly FixtureMatcher _fixtures = new();
    private readonly PlayerMatcher _players = new(timeProvider);

    /// <summary>The matches in play when they were last asked for.</summary>
    private IReadOnlyList<ApiFixture> _live = [];
    private DateTimeOffset _nextSearch = DateTimeOffset.MinValue;

    /// <summary>What the round under way has brought.</summary>
    private readonly List<(string LeagueCode, string MatchId)> _news = [];

    private ApiFootballOptions Options => options.Value;

    public MatchRatings? Get(string leagueCode, string matchId) => _ratings.TryGet((leagueCode, matchId), out var ratings) ? ratings : null;

    public async Task<IReadOnlyList<(string LeagueCode, string MatchId)>> RefreshAsync(CancellationToken cancellationToken = default)
    {
        // Two rounds at once would ask about the same match twice.
        if (!await _oneRound.WaitAsync(0, cancellationToken))
        {
            return [];
        }

        try
        {
            var watched = viewers.Watched().Where(match => Options.Leagues.Contains(match.LeagueCode)).ToHashSet();
            var wanted = watched.Union(awaited.Matches.Where(match => Options.Leagues.Contains(match.LeagueCode))).ToHashSet();
            if (wanted.Count == 0 && _followed.Count == 0)
            {
                return [];
            }

            await UpdateFollowedAsync(wanted, cancellationToken);
            await LookAfterTheEndAsync(cancellationToken);
            await SearchAsync(wanted, cancellationToken);
            await LookAtMatchesInPlayAsync(watched, cancellationToken);
            return [.. _news];
        }
        finally
        {
            _news.Clear();
            _oneRound.Release();
        }
    }

    public void Dispose() => _oneRound.Dispose();

    /// <summary>Takes in what the app itself knows: which matches are wanted, how each stands and who plays.</summary>
    private async Task UpdateFollowedAsync(HashSet<(string LeagueCode, string MatchId)> wanted, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var matches = await KnownMatchesAsync(cancellationToken);
        foreach (var key in wanted)
        {
            if (matches.TryGetValue(key, out var match) && match.Status.IsInPlay())
            {
                _followed.TryAdd(key, new Followed(match));
            }
        }

        foreach (var (key, followed) in _followed.ToList())
        {
            if (!matches.TryGetValue(key, out var match) || match.Status is MatchStatus.Postponed or MatchStatus.Cancelled or MatchStatus.Scheduled)
            {
                // Called off, or put back to another day: what was rated so far doesn't count for the match to come.
                _followed.Remove(key);
                if (match is not null)
                {
                    _ratings.Remove(key);
                }

                continue;
            }

            followed.Match = match;
            followed.EndedAt = match.Status.IsInPlay() ? null : followed.EndedAt ?? now;
            followed.Lineups = (await store.GetDetailAsync(key.LeagueCode, key.MatchId, cancellationToken))?.Detail.Lineups ?? followed.Lineups;
            if (followed.Fixture is { } fixture && !FixtureMatcher.IsSameTime(match, fixture))
            {
                followed.Fixture = null;
                _ratings.Remove(key);
            }

            if (followed.EndedAt is { } endedAt && (followed.Fixture is null || now - endedAt > GiveUpAfter))
            {
                _followed.Remove(key);
            }
        }
    }

    /// <summary>First in every round: these ratings are the ones that stay.</summary>
    private async Task LookAfterTheEndAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var due = _followed
            .Where(entry => entry.Value.EndedAt is { } endedAt
                && now - endedAt >= FinalLooks[entry.Value.FinalLooks]
                && (entry.Value.AskedAt is not { } askedAt || now - askedAt >= Options.Interval))
            .OrderBy(entry => Importance(entry.Key.LeagueCode))
            .ToList();
        foreach (var (key, followed) in due)
        {
            if (!await LookAsync(followed, keep: 0, isFinal: followed.FinalLooks == FinalLooks.Count - 1, cancellationToken))
            {
                return;
            }

            // Whether it brought anything or not: exactly so many requests were kept aside.
            if (++followed.FinalLooks == FinalLooks.Count)
            {
                _followed.Remove(key);
            }
        }
    }

    /// <summary>One list tells the numbers of all matches in play, so it is asked for only when a match isn't in the last one.</summary>
    private async Task SearchAsync(HashSet<(string LeagueCode, string MatchId)> wanted, CancellationToken cancellationToken)
    {
        Followed[] Missing() => _followed
            .Where(entry => entry.Value.Fixture is null && entry.Value.Searches < MostSearches && IsReady(entry.Key, entry.Value, wanted))
            .Select(entry => entry.Value)
            .ToArray();

        FindIn(_live, Missing());
        var missing = Missing();
        var now = timeProvider.GetUtcNow();

        // Finding a match is of no use without a request left to ask about it, and to look at it after the end.
        var keep = KeptForLater() + 1 + FinalLooks.Count;
        if (missing.Length == 0 || now < _nextSearch || !await IsCountKnownAsync(cancellationToken))
        {
            return;
        }

        var answer = await client.GetLiveFixturesAsync(keep, cancellationToken);
        if (!answer.WasSent)
        {
            return;
        }

        _nextSearch = now + BetweenSearches;
        if (answer.Value is not { } live)
        {
            return;
        }

        _live = live;
        foreach (var followed in missing)
        {
            followed.Searches++;
        }

        FindIn(live, missing);
        foreach (var followed in missing.Where(match => match is { Fixture: null, Searches: MostSearches }))
        {
            LogNotFound(followed.Match.Id, followed.Match.LeagueCode);
        }
    }

    private void FindIn(IReadOnlyList<ApiFixture> live, IEnumerable<Followed> missing)
    {
        foreach (var followed in missing)
        {
            followed.Fixture = _fixtures.Find(followed.Match, live);
        }
    }

    private async Task LookAtMatchesInPlayAsync(HashSet<(string LeagueCode, string MatchId)> watched, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var inPlay = _followed.Where(entry => entry.Value.Fixture is not null && IsReady(entry.Key, entry.Value, watched)).ToList();
        if (inPlay.Count == 0 || !await IsCountKnownAsync(cancellationToken))
        {
            return;
        }

        var keep = KeptForLater();
        var interval = Interval(inPlay.Select(entry => entry.Value), quota.Spendable(keep), now);
        var due = inPlay
            .Where(entry => entry.Value.AskedAt is not { } askedAt || now - askedAt >= interval * Math.Pow(2, Math.Min(entry.Value.InVain, 2)))
            // During the break nothing changes, so one look is enough.
            .Where(entry => entry.Value is not { Match.Status: MatchStatus.HalfTime, AskedAtHalfTime: true })
            .OrderBy(entry => Importance(entry.Key.LeagueCode))
            .ThenBy(entry => entry.Value.AskedAt ?? DateTimeOffset.MinValue)
            .ToList();
        foreach (var (_, followed) in due)
        {
            if (!await LookAsync(followed, keep, isFinal: false, cancellationToken))
            {
                return;
            }
        }
    }

    /// <summary>
    /// As often as set, or as often as the day's requests allow if that is less: better a match with a rating every
    /// eight minutes to its end than one with none in the last half hour.
    /// </summary>
    private TimeSpan Interval(IEnumerable<Followed> inPlay, int spendable, DateTimeOffset now)
    {
        var minutesLeft = inPlay.Sum(followed => Math.Clamp((MatchLength - (now - followed.Match.KickoffUtc)).TotalMinutes, 10, MatchLength.TotalMinutes));
        var affordable = TimeSpan.FromMinutes(minutesLeft / Math.Max(1, spendable));
        return affordable > Options.Interval ? affordable : Options.Interval;
    }

    /// <returns>False if the quota or the missing count held the request back.</returns>
    private async Task<bool> LookAsync(Followed followed, int keep, bool isFinal, CancellationToken cancellationToken)
    {
        var (match, fixture, lineups) = (followed.Match, followed.Fixture, followed.Lineups);
        if (fixture is null || lineups is null || !await IsCountKnownAsync(cancellationToken))
        {
            return false;
        }

        var answer = await client.GetPlayersAsync(fixture.Id, keep, cancellationToken);
        if (!answer.WasSent)
        {
            return false;
        }

        var now = timeProvider.GetUtcNow();
        followed.AskedAt = now;
        followed.AskedAtHalfTime = match.Status == MatchStatus.HalfTime;

        // An answer without any rating we can place leaves the last ones standing.
        var key = (match.LeagueCode, match.Id);
        if (answer.Value is { } teams && _players.Match(lineups, fixture, teams) is { Count: > 0 } rated)
        {
            followed.InVain = 0;
            var before = Get(match.LeagueCode, match.Id)?.ByPlayer;
            var minute = PlayingTime.MinuteOf(match) ?? 0;
            var ratings = rated.ToDictionary(
                player => player.Key,
                player => new PlayerRating(
                    player.Value.Rating,
                    RatingHistory.Add(before?.GetValueOrDefault(player.Key)?.History ?? [], minute, player.Value.Rating!.Value),
                    Stats: player.Value.Stats),
                StringComparer.Ordinal);
            _ratings.Set(key, new MatchRatings(match.LeagueCode, match.Id, RatingSource.ApiFootball, now, isFinal, ratings), KeepRatings);
            _news.Add(key);
        }
        else
        {
            followed.InVain++;
            LogNothingNew(match.Id, match.LeagueCode);
        }

        return true;
    }

    /// <summary>After a start, at midnight and after a refusal the count has to be asked for before anything else.</summary>
    private async Task<bool> IsCountKnownAsync(CancellationToken cancellationToken) =>
        quota.IsKnown || await client.AskForCountAsync(cancellationToken);

    /// <summary>The requests for looking once more at every match being followed when it is over.</summary>
    private int KeptForLater() => _followed.Values.Where(followed => followed.Fixture is not null).Sum(followed => FinalLooks.Count - followed.FinalLooks);

    /// <summary>In play, wanted, under way for a while, and with line-ups: without them no rating could be placed.</summary>
    private bool IsReady((string LeagueCode, string MatchId) key, Followed followed, HashSet<(string LeagueCode, string MatchId)> wanted) =>
        wanted.Contains(key)
        && followed.Match.Status.IsInPlay()
        && followed.Lineups is not null
        && timeProvider.GetUtcNow() - followed.Match.KickoffUtc >= FirstLook;

    private int Importance(string leagueCode) => Options.Leagues.TakeWhile(code => code != leagueCode).Count();

    /// <summary>Yesterday's as well: a match can run past midnight, and its last look comes an hour later.</summary>
    private async Task<Dictionary<(string LeagueCode, string MatchId), Match>> KnownMatchesAsync(CancellationToken cancellationToken)
    {
        var today = IstanbulTime.Today(timeProvider);
        var matches = new Dictionary<(string LeagueCode, string MatchId), Match>();
        foreach (var leagueCode in Options.Leagues)
        {
            foreach (var date in new[] { today.AddDays(-1), today })
            {
                foreach (var match in (await store.GetAsync(leagueCode, date, cancellationToken))?.Scoreboard.Matches ?? [])
                {
                    matches[(leagueCode, match.Id)] = match;
                }
            }
        }

        return matches;
    }

    private sealed class Followed(Match match)
    {
        public Match Match { get; set; } = match;

        public MatchLineups? Lineups { get; set; }

        public ApiFixture? Fixture { get; set; }

        /// <summary>In how many lists the match was looked for.</summary>
        public int Searches { get; set; }

        public DateTimeOffset? AskedAt { get; set; }

        public bool AskedAtHalfTime { get; set; }

        /// <summary>How many answers in a row brought nothing. The next one is waited for longer.</summary>
        public int InVain { get; set; }

        /// <summary>When we first saw that it is over.</summary>
        public DateTimeOffset? EndedAt { get; set; }

        public int FinalLooks { get; set; }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Match {MatchId} ({LeagueCode}) can't be told for certain among API-Football's; it gets no player ratings")]
    private partial void LogNotFound(string matchId, string leagueCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "A request to API-Football brought no player ratings for match {MatchId} ({LeagueCode})")]
    private partial void LogNothingNew(string matchId, string leagueCode);
}
