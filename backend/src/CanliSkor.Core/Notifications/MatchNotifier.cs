using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Services;
using CanliSkor.Core.Time;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// One round of match notifications. For every match about to kick off that a subscriber follows: the reminder
/// half an hour before kickoff, and "line-ups are out" as soon as the provider has both starting elevens. For
/// every followed match in play: the kickoff, then each goal, missed penalty and red card as it appears in the
/// match's events, a penalty given or taken back (VAR), a goal taken back (VAR), half time, the second half and full time. Works from the scoreboards the poller keeps in the store, so a kickoff that was moved moves its
/// reminder, and a match postponed or cancelled gets none. Kept separate from the hosted service so it can be
/// unit-tested.
/// <para>
/// Whoever follows a player is told about them in the same round (MatchNotifier.Players.cs). One thing that happened is
/// one notification, however many reasons somebody has to hear of it: the team, the match, the scorer.
/// </para>
/// </summary>
public sealed partial class MatchNotifier(
    PushSubscriberRegistry subscribers,
    NotificationLog log,
    IPushSender sender,
    IMatchStore store,
    MatchDetailService details,
    LeagueInfoService leagues,
    IOptionsMonitor<FootballOptions> footballOptions,
    TimeProvider timeProvider,
    ILogger<MatchNotifier> logger)
{
    public static readonly TimeSpan ReminderLead = TimeSpan.FromMinutes(30);

    /// <summary>Line-ups come out about an hour before kickoff; looking starts a little earlier.</summary>
    public static readonly TimeSpan LineupWatchLead = TimeSpan.FromMinutes(75);

    /// <summary>How often one match's line-ups are looked for. Each look is a request to the provider.</summary>
    public static readonly TimeSpan LineupCheckInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// A match first seen in play by this minute counts as just kicked off: its kickoff is announced and all its
    /// events are news. Seen later (the server restarted mid-match), what happened so far is taken as known.
    /// </summary>
    public const int KickoffWindowMinutes = 5;

    /// <summary>
    /// An event is sent for this long after it was first seen: to anyone who follows the match by then, and again to
    /// a phone the push service couldn't reach. After that it is no news any more.
    /// </summary>
    public static readonly TimeSpan EventNewsFor = TimeSpan.FromMinutes(10);

    private static readonly Score NoGoals = new(0, 0);

    /// <summary>
    /// How long a goal or a missed penalty waits for the provider to say who: a goal the score has without an
    /// entry, or a miss entered only as the goalkeeper's save. Usually the name comes within seconds; after this the
    /// notification goes out with the team alone.
    /// </summary>
    public static readonly TimeSpan NameWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// For this long after a goal that the match's events don't have yet, the next round is to come soon. Events that don't
    /// catch up within it won't for the sake of a few seconds, so from then on the regular rounds do.
    /// </summary>
    public static readonly TimeSpan LookAgainFor = TimeSpan.FromMinutes(1);

    /// <summary>Bounded concurrency for push delivery so slow endpoints cannot head-of-line block other subscribers.</summary>
    private const int MaxConcurrentSends = 16;

    /// <returns>True if a goal is on the scoreboard that the match's events don't have yet: the next round should come soon.</returns>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        log.ForgetOld(now);

        if (subscribers.IsEmpty)
        {
            log.LeaveLiveMatches();
            return false;
        }

        _looksLeft = MaxPlayerLooksPerRound;

        // What is happening comes before what is still to come, and what the scoreboard has news of before everything else.
        var inPlay = (await MatchesInPlayAsync(now, cancellationToken)).OrderBy(match => HasNews(match) ? 0 : 1).ToList();
        foreach (var match in inPlay)
        {
            var followers = subscribers.FollowersOf(match);
            if (followers.Count == 0 && !HasFollowedPlayers(match))
            {
                log.LiveMatch(match.Id)?.IsBehind = true;
            }
            else if (followers.Count > 0 || IsDueForPlayers(match, now))
            {
                await NotifyInPlayAsync(match, followers, now, cancellationToken);
            }
        }

        foreach (var match in await UpcomingMatchesAsync(now, cancellationToken))
        {
            await NotifyUpcomingAsync(match, now, cancellationToken);
        }

        foreach (var match in inPlay)
        {
            await LookWhoPlaysAsync(match, now, cancellationToken);
        }

        return inPlay.Exists(match => log.LiveMatch(match.Id) is { IsBehind: false, BehindScoreSince: { } since } && now - since < LookAgainFor);
    }

    private async Task NotifyUpcomingAsync(Match match, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var followers = subscribers.FollowersOf(match);
        var untilKickoff = match.KickoffUtc - now;
        if (untilKickoff <= ReminderLead)
        {
            // The kickoff time is part of the name: a match moved to another time is reminded of again.
            var reminder = $"reminder:{match.Id}:{match.KickoffUtc.ToUnixTimeSeconds()}";
            await SendAsync(reminder, followers.Where(s => s.KickoffReminder),
                s => MatchNotificationText.KickoffReminder(match, untilKickoff, s.Language, CrestFor(s, match)), now, cancellationToken);
        }

        var waiting = log.NotSentTo(LineupsKey(match), followers.Where(s => s.LineupAlerts && !s.IsQuietAt(now)));
        var playersMayPlay = await MayFollowedPlayersPlayAsync(match, now, cancellationToken);
        if ((waiting.Count > 0 || playersMayPlay) && await LineupsAsync(match, now, cancellationToken) is { } lineups)
        {
            await TellLineupsAsync(match, lineups, waiting, untilKickoff, now, cancellationToken);
        }
    }

    private async Task NotifyInPlayAsync(Match match, List<PushSubscriber> followers, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var live = log.LiveMatch(match.Id);
        if (live is { IsBehind: true })
        {
            // Nobody wanted to hear about the match for a while. What happened meanwhile is no news to whoever does now.
            var missed = await DetailAsync(match, cancellationToken);
            if (missed is null)
            {
                return;
            }

            foreach (var key in missed.Events.Select(EventKey))
            {
                live.TakeAsKnown(key);
            }

            live.IsBehind = false;
            live.LastStatus = null;
            await NotifyEventsAsync(match, missed, live, followers, now, silently: true, cancellationToken);
        }

        if (live is null)
        {
            var justStarted = match.Status == MatchStatus.Live && (Minute(match.Clock) ?? 0) <= KickoffWindowMinutes;
            if (justStarted)
            {
                live = log.StartLiveMatch(match.Id, [], now, sawKickoff: true);
            }
            else
            {
                // Without the events so far nothing can be told apart as new: wait for the next round.
                var known = await DetailAsync(match, cancellationToken);
                if (known is null)
                {
                    return;
                }

                live = log.StartLiveMatch(match.Id, known.Events.Select(EventKey), now, sawKickoff: false);
                await NotifyEventsAsync(match, known, live, followers, now, silently: true, cancellationToken);
            }
        }

        live.LastScore = match.Score;

        // Half time and full time are only told when seen happening, not when the server starts in the break.
        var before = live.LastStatus;
        live.LastStatus = match.Status;
        if (before == MatchStatus.Live && match.Status == MatchStatus.HalfTime)
        {
            live.HalfTimeAt ??= now;
        }

        if (before == MatchStatus.HalfTime && match.Status == MatchStatus.Live)
        {
            live.SecondHalfAt ??= now;
        }

        if (before is (MatchStatus.Live or MatchStatus.HalfTime) && match.Status == MatchStatus.Finished)
        {
            live.FullTimeAt ??= now;
        }

        if (live.SawKickoff && now - live.StartedAt <= EventNewsFor)
        {
            await SendAsync($"kickoff:{match.Id}", followers,
                s => MatchNotificationText.Kickoff(match, s.Language, CrestFor(s, match)), now, cancellationToken);
        }

        var detail = await DetailAsync(match, cancellationToken);
        if (detail is not null)
        {
            await NotifyEventsAsync(match, detail, live, followers, now, silently: false, cancellationToken);
        }

        live.SettledAt = detail is not null && detail.Match.Score == match.Score && live.AnnouncedGoals.All(goal => goal.Entry is not null)
            && live.UnnamedGoalSince.Count == 0 ? now : null;

        live.BehindScoreSince = detail is not null && detail.Match.Score == match.Score && live.UnnamedGoalSince.Count == 0
            ? null
            : live.BehindScoreSince ?? now;

        // After the goals, so the final score comes last.
        if (live.HalfTimeAt is { } halfTime && now - halfTime <= EventNewsFor)
        {
            await SendAsync($"half-time:{match.Id}", followers,
                s => MatchNotificationText.HalfTime(match, s.Language, CrestFor(s, match)), now, cancellationToken);
        }

        if (live.SecondHalfAt is { } secondHalf && now - secondHalf <= EventNewsFor)
        {
            await SendAsync($"second-half:{match.Id}", followers,
                s => MatchNotificationText.SecondHalf(match, s.Language, CrestFor(s, match)), now, cancellationToken);
        }

        if (live.FullTimeAt is { } fullTime && now - fullTime <= EventNewsFor)
        {
            await SendAsync($"full-time:{match.Id}", followers,
                s => MatchNotificationText.FullTime(match, s.Language, CrestFor(s, match)), now, cancellationToken);
        }

        // A finished match is followed a little longer, for phones the full time didn't reach yet, then let go.
        if (match.Status == MatchStatus.Finished && (live.FullTimeAt is null || now - live.FullTimeAt > EventNewsFor))
        {
            live.Over = true;
        }
    }

    /// <summary>
    /// The events of a match in play, in order. Goals go by the score that comes with the events: an entry beyond
    /// it is a goal entered twice (or one the score hasn't caught up with yet) and isn't counted, a goal the
    /// score has without an entry is announced without its scorer once <see cref="NameWait"/> has passed,
    /// and a goal is taken back only when the score goes down, whatever happens to its entry. The provider's entries
    /// come and go (entered twice, removed, entered again); the score is what it settles on.
    /// </summary>
    /// <param name="silently">Only take note of what is there (the server started mid-match): it is no news.</param>
    private async Task NotifyEventsAsync(
        Match match, MatchDetail detail, LiveMatchLog live, List<PushSubscriber> followers, DateTimeOffset now, bool silently, CancellationToken cancellationToken)
    {
        if (detail.Lineups is { } lineups)
        {
            log.RecordPlayers(match.Id, MatchPlayers.Of(lineups, now));
        }

        bool IsNews(string key)
        {
            if (silently)
            {
                live.TakeAsKnown(key);
                return false;
            }

            return now - live.FirstSeen(key, now) <= EventNewsFor;
        }

        var score = detail.Match.Score ?? NoGoals;
        var present = detail.Events.Select(EventKey).ToHashSet();
        // The score at each point of the match: goal entries so far, as far as the score has room for them.
        var counted = NoGoals;
        foreach (var matchEvent in detail.Events)
        {
            var key = EventKey(matchEvent);
            if (IsGoal(matchEvent.Type))
            {
                var side = matchEvent.Side;
                if (Goals(counted, side) >= Goals(score, side))
                {
                    continue;
                }

                counted = WithGoal(counted, side);
                if (FindGoal(live, key, side, score, present, silently ? null : now) is not { } goal)
                {
                    continue;
                }

                NoteCorrections(match, live, goal, matchEvent, now, silently);
                (goal.Entry, goal.EntryKey) = (matchEvent, key);

                // Told again each round while it is news: whoever has it is skipped, a phone it couldn't reach is tried again.
                var after = counted;
                await TellAsync(
                    match,
                    now - goal.NewsSince <= EventNewsFor ? GoalKey(match, goal) : null,
                    followers,
                    [.. Credits(match, goal, matchEvent).Where(credit => IsNews(credit.Key))],
                    told => told.ForMatch || told.Of(PlayerAlerts.Goal) is not null
                        ? MatchNotificationText.Event(match, matchEvent, after, goal.Key, told.Language, told.Of(PlayerAlerts.Assist)?.Name)!
                        : MatchNotificationText.Assist(match, matchEvent, after, goal.Key, told.Language),
                    now, cancellationToken);
                continue;
            }

            // A miss known only from the goalkeeper's save: the taker's entry usually follows within seconds.
            var isNews = !silently && now - live.FirstSeen(key, now) <= EventNewsFor;
            var waitingForName = matchEvent.Type == MatchEventType.PenaltyMissed && matchEvent.Player is null
                && now - live.FirstSeen(key, now) < NameWait;
            if (IsNotified(matchEvent.Type) && !waitingForName)
            {
                var at = counted;
                var card = CardOf(match, live, matchEvent);
                await TellAsync(
                    match,
                    isNews ? $"event:{match.Id}:{key}" : null,
                    followers,
                    card is not null && IsNews(card.Key) ? [card] : [],
                    told => MatchNotificationText.Event(match, matchEvent, at, key, told.Language)!, now, cancellationToken);
            }
            else if (CardOf(match, live, matchEvent) is { } yellow && IsNews(yellow.Key))
            {
                await TellAsync(match, null, [], [yellow], told => MatchNotificationText.YellowCard(match, matchEvent, told.Language), now, cancellationToken);
            }
        }

        foreach (var side in new[] { TeamSide.Home, TeamSide.Away })
        {
            await NotifyUnnamedGoalsAsync(match, side, score, live, followers, now, silently, cancellationToken);
            TakeBackGoals(side, score, present, live, now);
        }

        foreach (var (goal, at) in live.DisallowedGoals.Values)
        {
            if (!silently && now - at <= EventNewsFor)
            {
                await SendAsync($"disallowed:{match.Id}:{goal.Key}", followers.UnionBy(ToldOf(match, goal), s => s.Id),
                    s => MatchNotificationText.GoalDisallowed(match, goal.Side, goal.Entry, score, goal.Key, s.Language), now, cancellationToken);
            }
        }

        await NotifyPlayersAsync(match, detail, live, IsNews, now, silently, cancellationToken);
    }

    /// <summary>
    /// The goal an entry belongs to. The score decides how many there are: with room for one more it is a new one, else
    /// the entry is of a goal announced before it came, or of one whose own entry is gone since.
    /// </summary>
    /// <param name="newsSince">For a new one.</param>
    /// <returns>Null for another entry of a goal that has one.</returns>
    private static AnnouncedGoal? FindGoal(
        LiveMatchLog live, string entryKey, TeamSide side, Score score, HashSet<string> present, DateTimeOffset? newsSince)
    {
        if (live.AnnouncedGoals.Find(goal => goal.EntryKey == entryKey) is { } known)
        {
            return known;
        }

        if (live.AnnouncedGoals.Count(goal => goal.Side == side) >= Goals(score, side))
        {
            return live.AnnouncedGoals.Find(goal => goal.Side == side && !HasEntry(goal, present));
        }

        var added = new AnnouncedGoal(entryKey, side, newsSince);
        live.AnnouncedGoals.Add(added);
        return added;
    }

    private static bool HasEntry(AnnouncedGoal goal, HashSet<string> present) => goal.EntryKey is { } key && present.Contains(key);

    private static string GoalKey(Match match, AnnouncedGoal goal) => $"event:{match.Id}:{goal.Key}";

    /// <summary>Goals the score has that no entry names yet: waited for a while, then announced without a scorer.</summary>
    private async Task NotifyUnnamedGoalsAsync(
        Match match, TeamSide side, Score score, LiveMatchLog live, List<PushSubscriber> followers, DateTimeOffset now, bool silently, CancellationToken cancellationToken)
    {
        var missing = Goals(score, side) - live.AnnouncedGoals.Count(g => g.Side == side);
        if (missing <= 0)
        {
            live.UnnamedGoalSince.Remove(side);
            return;
        }

        var since = live.UnnamedGoalSince.TryGetValue(side, out var first) ? first : live.UnnamedGoalSince[side] = now;
        if (!silently && now - since < NameWait)
        {
            return;
        }

        for (var i = 0; i < missing; i++)
        {
            // Monotonic sequence per side so a goal scored after a VAR disallowal never collides with the old key.
            var number = live.NextUnnamedGoalNumber(side);
            var key = $"score:{side}:{number}";
            var goal = new AnnouncedGoal(key, side, silently ? null : now);
            live.AnnouncedGoals.Add(goal);
            if (!silently)
            {
                await SendAsync(GoalKey(match, goal), followers,
                    s => MatchNotificationText.GoalWithoutScorer(match, side, score, key, s.Language), now, cancellationToken);
            }
        }

        live.UnnamedGoalSince.Remove(side);
    }

    /// <summary>
    /// When the score has fewer goals for a side than were announced, the difference was taken back (VAR): the
    /// goals whose entries are gone, else the latest ones.
    /// </summary>
    private static void TakeBackGoals(TeamSide side, Score score, HashSet<string> present, LiveMatchLog live, DateTimeOffset now)
    {
        while (live.AnnouncedGoals.Count(g => g.Side == side) > Goals(score, side))
        {
            var ofSide = live.AnnouncedGoals.Where(g => g.Side == side).ToList();
            var goal = ofSide.LastOrDefault(g => !HasEntry(g, present)) ?? ofSide[^1];
            live.AnnouncedGoals.Remove(goal);
            live.DisallowedGoals[goal.Key] = (goal, now);
        }
    }

    private static int Goals(Score score, TeamSide side) => side == TeamSide.Home ? score.Home : score.Away;

    private static Score WithGoal(Score score, TeamSide side) =>
        side == TeamSide.Home ? score with { Home = score.Home + 1 } : score with { Away = score.Away + 1 };

    private static bool IsGoal(MatchEventType type) => type is MatchEventType.Goal or MatchEventType.PenaltyGoal or MatchEventType.OwnGoal;

    private static bool IsNotified(MatchEventType type) => IsGoal(type)
        || type is MatchEventType.PenaltyMissed or MatchEventType.RedCard or MatchEventType.PenaltyAwarded or MatchEventType.PenaltyCancelled;

    /// <summary>
    /// What tells an event apart: the provider's id, which survives corrections (another scorer, another minute),
    /// else what the event is. Penalties go by the clock instead: they come from the commentary, whose ids don't hold
    /// (a missed one is entered twice, as the taker's miss and the goalkeeper's save; a fresh line comes without its
    /// play's id and gets it a little later). A miss also goes by the team that took it; a penalty given or taken
    /// back by the clock alone, as only one is given at a time.
    /// </summary>
    internal static string EventKey(MatchEvent matchEvent) => matchEvent.Type switch
    {
        MatchEventType.PenaltyMissed => $"{matchEvent.Type}:{matchEvent.Side}:{matchEvent.Clock}",
        // One penalty decision at a time for the whole match: should the provider's line name the other team a
        // moment later, that is the same penalty, not one for each side.
        MatchEventType.PenaltyAwarded or MatchEventType.PenaltyCancelled => $"{matchEvent.Type}:{matchEvent.Clock}",
        _ => matchEvent.Id ?? $"{matchEvent.Type}:{matchEvent.Side}:{matchEvent.PlayerId ?? matchEvent.Player}:{matchEvent.Clock}",
    };

    /// <summary>The minute a clock shows, without added time: 57 for "57'", 45 for "45'+2'"; null without a clock.</summary>
    private static int? Minute(string? clock)
    {
        var digits = new string((clock ?? "").TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, out var minute) ? minute : null;
    }

    /// <summary>The crest of the subscriber's own team if it plays in the match, else the home team's.</summary>
    private static string? CrestFor(PushSubscriber subscriber, Match match) =>
        !subscriber.TeamIds.Contains(match.HomeTeam.Id) && subscriber.TeamIds.Contains(match.AwayTeam.Id)
            ? match.AwayTeam.LogoUrl
            : match.HomeTeam.LogoUrl;

    /// <summary>Best effort: null if the provider fails, and the next round tries again.</summary>
    private async Task<MatchDetail?> DetailAsync(Match match, CancellationToken cancellationToken)
    {
        try
        {
            // Cached for one poll interval, and reloaded as soon as the scoreboard shows a new score or status.
            return (await details.GetAsync(match.LeagueCode, match.Id, cancellationToken))?.Detail;
        }
        catch (FootballDataProviderException ex)
        {
            LogDetailFailed(ex, match.LeagueCode, match.Id);
            return null;
        }
    }

    /// <summary>
    /// Matches in play, and matches that ended since the last round (their last events and the final whistle may
    /// have come together).
    /// </summary>
    private async Task<IReadOnlyList<Match>> MatchesInPlayAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var today = IstanbulTime.DateOf(now);
        var matches = new Dictionary<string, Match>();

        foreach (var leagueCode in footballOptions.CurrentValue.Leagues)
        {
            // A match after midnight is still filed under the day it kicked off.
            foreach (var date in new[] { today.AddDays(-1), today })
            {
                var snapshot = await store.GetAsync(leagueCode, date, cancellationToken);
                foreach (var match in snapshot?.Scoreboard.Matches ?? [])
                {
                    if (match.Status.IsInPlay() || (match.Status == MatchStatus.Finished && log.LiveMatch(match.Id) is { Over: false }))
                    {
                        matches[$"{match.LeagueCode}/{match.Id}"] = match;
                    }
                }
            }
        }

        return [.. matches.Values];
    }

    /// <summary>Matches still to be played that kick off within <see cref="LineupWatchLead"/>.</summary>
    private async Task<IReadOnlyList<Match>> UpcomingMatchesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var today = IstanbulTime.DateOf(now);
        var matches = new Dictionary<string, Match>();

        foreach (var leagueCode in footballOptions.CurrentValue.Leagues)
        {
            // Around midnight the next kickoff may be filed under the day before or after.
            foreach (var date in new[] { today.AddDays(-1), today, today.AddDays(1) })
            {
                var snapshot = await store.GetAsync(leagueCode, date, cancellationToken);
                foreach (var match in snapshot?.Scoreboard.Matches ?? [])
                {
                    // Scheduled only: not postponed, not cancelled, not started.
                    if (match.Status == MatchStatus.Scheduled && match.KickoffUtc > now && match.KickoffUtc - now <= LineupWatchLead)
                    {
                        matches[$"{match.LeagueCode}/{match.Id}"] = match;
                    }
                }
            }
        }

        return [.. matches.Values];
    }

    /// <summary>Best effort: null as long as they aren't there, or can't be loaded.</summary>
    private async Task<MatchLineups?> LineupsAsync(Match match, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var last = log.LastLineupCheck(match.Id);
        if (last is not null && (last.Lineups is not null || now - last.At < LineupCheckInterval))
        {
            return last.Lineups;
        }

        // A failed look is repeated a minute later, and must not hold up the other matches.
        MatchLineups? lineups = null;
        try
        {
            lineups = (await details.RefreshAsync(match.LeagueCode, match.Id, cancellationToken))?.Detail.Lineups;
        }
        catch (FootballDataProviderException ex)
        {
            LogLineupCheckFailed(ex, match.LeagueCode, match.Id);
        }

        log.RecordLineupCheck(match.Id, new LineupCheck(now, lineups));
        if (lineups is not null)
        {
            log.RecordPlayers(match.Id, MatchPlayers.Of(lineups, now));
        }

        return lineups;
    }

    private static string LineupsKey(Match match) => $"lineups:{match.Id}";

    /// <summary>One notification that is about the match alone.</summary>
    private Task SendAsync(
        string notification,
        IEnumerable<PushSubscriber> recipients,
        Func<PushSubscriber, PushNotification> write,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        SendAsync([.. log.NotSentTo(notification, recipients).Select(s => new Told(s, notification))], told => write(told.Subscriber), now, cancellationToken);

    /// <summary>
    /// One thing that happened, to everybody it is news for and once to each, whether they follow the match, one of the
    /// players it is about, or both.
    /// </summary>
    /// <param name="notification">What it is called for <paramref name="followers"/>; null if it is nothing for them, or no news any more.</param>
    /// <param name="players">The players it is about, each with what it is for them.</param>
    private Task TellAsync(
        Match match,
        string? notification,
        IReadOnlyList<PushSubscriber> followers,
        IReadOnlyList<PlayerNews> players,
        Func<Told, PushNotification> write,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var told = notification is null ? [] : log.NotSentTo(notification, followers).ToDictionary(s => s.Id, s => new Told(s, notification));
        foreach (var news in players)
        {
            foreach (var subscriber in log.NotSentTo(news.Key, subscribers.FollowersOf(news.PlayerId, news.Alert, match)))
            {
                if (!told.TryGetValue(subscriber.Id, out var one))
                {
                    told[subscriber.Id] = one = new Told(subscriber, null);
                }

                one.Players.Add(news);
            }
        }

        return SendAsync(told.Values, write, now, cancellationToken);
    }

    private async Task SendAsync(
        IReadOnlyCollection<Told> pending, Func<Told, PushNotification> write, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Not taken as sent: what is still news when their quiet hours end reaches them then.
        pending = [.. pending.Where(told => !told.Subscriber.IsQuietAt(now))];
        if (pending.Count == 0)
        {
            return;
        }

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = MaxConcurrentSends,
            CancellationToken = cancellationToken,
        };

        await Parallel.ForEachAsync(pending, options, async (told, ct) =>
        {
            var outcome = await sender.SendAsync(told.Subscriber, write(told).For(told.Subscriber), ct);
            if (outcome == PushOutcome.Gone)
            {
                await subscribers.ForgetAsync(told.Subscriber, ct);
            }

            // A failed one stays open and is tried again on the next round; an unconfirmed one is taken as sent.
            if (outcome != PushOutcome.Failed)
            {
                foreach (var notification in told.Notifications)
                {
                    log.MarkSent(notification, told.Subscriber.Id, now);
                }
            }
        });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading the events of match {MatchId} ({LeagueCode}) for notifications failed")]
    private partial void LogDetailFailed(Exception exception, string leagueCode, string matchId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Looking for the line-ups of match {MatchId} ({LeagueCode}) failed")]
    private partial void LogLineupCheckFailed(Exception exception, string leagueCode, string matchId);
}
