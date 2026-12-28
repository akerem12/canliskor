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
/// <item>Only matches whose page is open are asked about, each once for everybody, in a steady rhythm while in play.</item>
/// <item>The rhythm slows down if the day's requests wouldn't last until the end of today's matches, those to come
/// included.</item>
/// <item>A match once followed is looked at twice more after it is over, when the ratings settle. The requests for that
/// are kept aside from the beginning.</item>
/// <item>One that is over already when somebody opens it, today's or yesterday's, is looked up once, if today's matches
/// leave a request for it.</item>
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

    /// <summary>How long to wait before a day's list of matches is asked for once more.</summary>
    public static readonly TimeSpan BetweenSearches = TimeSpan.FromMinutes(20);

    /// <summary>A match not found in so many lists isn't there, or can't be told for certain.</summary>
    public const int MostSearches = 2;

    /// <summary>However many matches are still to come today, looking up one that is over may cost what is beyond this.</summary>
    public const int MostKeptForToday = 60;

    /// <summary>A match that is over and brought nothing, or had its last look, isn't looked up again for so long.</summary>
    private static readonly TimeSpan LookLateAgainAfter = TimeSpan.FromHours(12);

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

    private readonly ExpiringMap<(string LeagueCode, string MatchId), bool> _lookedLate = new(MostMatches, timeProvider);

    /// <summary>The matches of a day (UTC), and when they were last asked for.</summary>
    private readonly Dictionary<DateOnly, DayOfFixtures> _days = [];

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

            var matches = await KnownMatchesAsync(cancellationToken);
            var toCome = MinutesToCome(matches.Values);
            var keptForToday = Math.Min(MostKeptForToday, (int)Math.Ceiling(toCome / Options.Interval.TotalMinutes));
            await UpdateFollowedAsync(wanted, matches, cancellationToken);
            await SearchAsync(wanted, keptForToday, cancellationToken);
            await LookAfterTheEndAsync(keptForToday, cancellationToken);
            await LookAtMatchesInPlayAsync(watched, toCome, cancellationToken);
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
    private async Task UpdateFollowedAsync(
        HashSet<(string LeagueCode, string MatchId)> wanted, Dictionary<(string LeagueCode, string MatchId), Match> matches, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var key in wanted)
        {
            if (!matches.TryGetValue(key, out var match) || _followed.ContainsKey(key))
            {
                continue;
            }

            if (match.Status.IsInPlay())
            {
                _followed[key] = new Followed(match);
            }
            else if (match.Status == MatchStatus.Finished && Get(key.LeagueCode, key.MatchId) is not { IsFinal: true } && !_lookedLate.TryGet(key, out _))
            {
                // Nobody looked while it was on, or we have been restarted since. One look at what became of it will do.
                var endedAt = match.KickoffUtc + MatchLength;
                _followed[key] = new Followed(match) { IsLate = true, EndedAt = endedAt, FinalLooks = now - endedAt >= FinalLooks[^1] ? FinalLooks.Count - 1 : 0 };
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

            if (followed.EndedAt is { } ended && (followed.IsLate ? !wanted.Contains(key) : now - ended > GiveUpAfter))
            {
                _followed.Remove(key);
            }
            else if (followed is { EndedAt: not null, Fixture: null } && (followed.Searches >= MostSearches || !IsListed(match)))
            {
                _followed.Remove(key);
                _lookedLate.Set(key, true, LookLateAgainAfter);
            }
        }
    }

    /// <summary>These ratings are the ones that stay, so a match that was followed comes before one that is only looked up.</summary>
    private async Task LookAfterTheEndAsync(int keptForToday, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var due = _followed
            .Where(entry => entry.Value is { EndedAt: { } endedAt, Fixture: not null, Lineups: not null }
                && now - endedAt >= FinalLooks[entry.Value.FinalLooks]
                && (entry.Value.AskedAt is not { } askedAt || now - askedAt >= Options.Interval))
            .OrderBy(entry => entry.Value.IsLate)
            .ThenBy(entry => Importance(entry.Key.LeagueCode))
            .ToList();
        foreach (var (key, followed) in due)
        {
            var keep = followed.IsLate ? KeptForLater() + keptForToday : 0;
            if (!await LookAsync(followed, keep, isFinal: followed.FinalLooks == FinalLooks.Count - 1, cancellationToken))
            {
                return;
            }

            // Whether it brought anything or not: exactly so many requests were kept aside.
            if (++followed.FinalLooks == FinalLooks.Count)
            {
                _followed.Remove(key);
                _lookedLate.Set(key, true, LookLateAgainAfter);
            }
        }
    }

    /// <summary>One list tells the numbers of all matches of a day, so it is asked for once, and again only when a match isn't in it.</summary>
    private async Task SearchAsync(HashSet<(string LeagueCode, string MatchId)> wanted, int keptForToday, CancellationToken cancellationToken)
    {
        List<Followed> Missing() => _followed
            .Where(entry => entry.Value.Fixture is null && entry.Value.Searches < MostSearches && IsReady(entry.Key, entry.Value, wanted) && IsListed(entry.Value.Match))
            .OrderBy(entry => entry.Value.IsLate)
            .ThenBy(entry => Importance(entry.Key.LeagueCode))
            .Select(entry => entry.Value)
            .ToList();

        var now = timeProvider.GetUtcNow();
        foreach (var followed in Missing())
        {
            if (_days.TryGetValue(DateOf(followed.Match), out var known))
            {
                followed.Fixture = _fixtures.Find(followed.Match, known.Fixtures);
            }
        }

        foreach (var day in Missing().GroupBy(followed => DateOf(followed.Match)))
        {
            // Finding a match is of no use without a request left to ask about it, and to look at it after the end.
            var keep = KeptForLater() + 1 + (day.All(followed => followed.IsLate) ? keptForToday : FinalLooks.Count);
            if ((_days.TryGetValue(day.Key, out var last) && now - last.AskedAt < BetweenSearches) || !await IsCountKnownAsync(cancellationToken))
            {
                continue;
            }

            var answer = await client.GetFixturesAsync(day.Key, keep, cancellationToken);
            if (!answer.WasSent)
            {
                continue;
            }

            // A failed one counts as well: it isn't asked again at once.
            _days[day.Key] = new DayOfFixtures(answer.Value ?? last?.Fixtures ?? [], now);
            if (answer.Value is not { } fixtures)
            {
                continue;
            }

            foreach (var followed in day)
            {
                followed.Searches++;
                followed.Fixture = _fixtures.Find(followed.Match, fixtures);
                if (followed is { Fixture: null, Searches: MostSearches })
                {
                    LogNotFound(followed.Match.Id, followed.Match.LeagueCode);
                }
            }
        }

        foreach (var old in _days.Keys.Where(date => !IsListed(date)).ToList())
        {
            _days.Remove(old);
        }
    }

    private async Task LookAtMatchesInPlayAsync(HashSet<(string LeagueCode, string MatchId)> watched, double minutesToCome, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var inPlay = _followed.Where(entry => entry.Value is { Fixture: not null, EndedAt: null } && IsReady(entry.Key, entry.Value, watched)).ToList();
        if (inPlay.Count == 0 || !await IsCountKnownAsync(cancellationToken))
        {
            return;
        }

        var keep = KeptForLater();
        var interval = Interval(inPlay.Select(entry => entry.Value), minutesToCome, quota.Spendable(keep), now);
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
    /// eight minutes to its end than one with none in the last half hour, or none for tonight's.
    /// </summary>
    private TimeSpan Interval(IEnumerable<Followed> inPlay, double minutesToCome, int spendable, DateTimeOffset now)
    {
        var minutesLeft = minutesToCome + inPlay.Sum(followed => Math.Clamp((MatchLength - (now - followed.Match.KickoffUtc)).TotalMinutes, 10, MatchLength.TotalMinutes));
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

        var key = (match.LeagueCode, match.Id);
        var before = Get(match.LeagueCode, match.Id);
        var played = answer.Value is { } teams ? _players.Match(lineups, fixture, teams) : new Dictionary<string, ApiPlayer>();
        var isRated = played.Values.Any(player => player.Rating is not null);
        followed.InVain = isRated ? 0 : followed.InVain + 1;
        if (!isRated)
        {
            LogNothingNew(match.Id, match.LeagueCode);
        }

        // An answer without any rating we can place leaves the last ones standing. Where there were none, the players'
        // statistics are worth keeping: our own rating may do with them.
        if (played.Count > 0 && (isRated || before is not { HasAny: true }))
        {
            var minute = PlayingTime.MinuteOf(match) ?? 0;
            var ratings = played.ToDictionary(
                player => player.Key,
                player => new PlayerRating(
                    player.Value.Rating,
                    player.Value.Rating is { } value ? RatingHistory.Add(before?.ByPlayer.GetValueOrDefault(player.Key)?.History ?? [], minute, value) : [],
                    Stats: player.Value.Stats),
                StringComparer.Ordinal);
            _ratings.Set(key, new MatchRatings(match.LeagueCode, match.Id, RatingSource.ApiFootball, now, isFinal, ratings, IsThin: IsThin(lineups, ratings)), KeepRatings);
            _news.Add(key);
        }

        return true;
    }

    /// <summary>Whether fewer than half of those who have played long enough to be rated are.</summary>
    private static bool IsThin(MatchLineups lineups, Dictionary<string, PlayerRating> ratings)
    {
        var played = lineups.All().Where(player => player.MinutesPlayed >= CanliSkorRating.FewestMinutes).ToList();
        return played.Count(player => ratings.GetValueOrDefault(player.Id)?.Value is not null) * 2 < played.Count;
    }

    /// <summary>After a start, at midnight and after a refusal the count has to be asked for before anything else.</summary>
    private async Task<bool> IsCountKnownAsync(CancellationToken cancellationToken) =>
        quota.IsKnown || await client.AskForCountAsync(cancellationToken);

    /// <summary>The requests for looking once more at every match being followed when it is over.</summary>
    private int KeptForLater() => _followed.Values.Where(followed => followed is { Fixture: not null, IsLate: false }).Sum(followed => FinalLooks.Count - followed.FinalLooks);

    /// <summary>
    /// How long the matches still to be played today would be asked about, in minutes. "Today" is the API's: its count starts
    /// anew at midnight UTC.
    /// </summary>
    private double MinutesToCome(IEnumerable<Match> matches)
    {
        var now = timeProvider.GetUtcNow();
        return matches.Count(match => match.Status == MatchStatus.Scheduled && match.KickoffUtc > now && DateOf(match) == DateOf(now)) * MatchLength.TotalMinutes;
    }

    private static DateOnly DateOf(Match match) => DateOf(match.KickoffUtc);

    private static DateOnly DateOf(DateTimeOffset time) => DateOnly.FromDateTime(time.UtcDateTime);

    /// <summary>The free plan refuses the list of any day before yesterday, and a refusal stops everything for an hour.</summary>
    private bool IsListed(DateOnly date) => date >= DateOf(timeProvider.GetUtcNow()).AddDays(-1);

    private bool IsListed(Match match) => IsListed(DateOf(match));

    /// <summary>Begun a while ago, wanted, and with line-ups: without them no rating could be placed.</summary>
    private bool IsReady((string LeagueCode, string MatchId) key, Followed followed, HashSet<(string LeagueCode, string MatchId)> wanted) =>
        wanted.Contains(key)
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

    private sealed record DayOfFixtures(IReadOnlyList<ApiFixture> Fixtures, DateTimeOffset AskedAt);

    private sealed class Followed(Match match)
    {
        public Match Match { get; set; } = match;

        public MatchLineups? Lineups { get; set; }

        public ApiFixture? Fixture { get; set; }

        /// <summary>It was over when somebody first wanted it.</summary>
        public bool IsLate { get; init; }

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
