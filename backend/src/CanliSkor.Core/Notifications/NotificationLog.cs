using System.Collections.Concurrent;
using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// What has been sent already, so no browser is told the same thing twice however often the notifier runs, when
/// each match's line-ups were last looked for, and which events of the matches in play have been seen.
/// <para>
/// Kept in memory; writing down every send would keep the database busy all evening. After a restart, what happened in a match
/// before is taken as known (<see cref="StartLiveMatch"/>) and not sent again; what happens while the server is
/// down is not sent at all. Only a reminder or "line-ups are out" for a match still to come can go out a second time
/// then: better than not at all, and it takes the first one's place on the screen, as both have the same tag.
/// </para>
/// </summary>
public sealed class NotificationLog
{
    /// <summary>Entries older than this are about matches long over.</summary>
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromHours(24);

    /// <summary>
    /// How many sends are remembered at most, about 25 MB. Past that the notifications last sent the longest time ago
    /// are forgotten, which are no news any more.
    /// </summary>
    internal const int MaxSends = 500_000;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Sent> _sent = new(StringComparer.Ordinal);
    private int _sends;

    private readonly ConcurrentDictionary<string, LineupCheck> _lineupChecks = new();
    private readonly ConcurrentDictionary<string, LiveMatchLog> _liveMatches = new();
    private readonly ConcurrentDictionary<string, MatchPlayers> _players = new();

    /// <summary>
    /// Those of <paramref name="subscribers"/> the notification hasn't gone to yet. It goes by the subscription, not its address, so a
    /// phone that got a new address in the middle of a match isn't told its half time again.
    /// </summary>
    public List<PushSubscriber> NotSentTo(string notification, IEnumerable<PushSubscriber> subscribers)
    {
        lock (_lock)
        {
            return _sent.TryGetValue(notification, out var sent)
                ? [.. subscribers.Where(subscriber => !sent.To.Contains(subscriber.Id))]
                : [.. subscribers];
        }
    }

    /// <param name="recipient">The subscriber's id.</param>
    public bool WasSent(string notification, Guid recipient)
    {
        lock (_lock)
        {
            return _sent.TryGetValue(notification, out var sent) && sent.To.Contains(recipient);
        }
    }

    /// <param name="recipient">The subscriber's id.</param>
    public void MarkSent(string notification, Guid recipient, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (!_sent.TryGetValue(notification, out var sent))
            {
                _sent[notification] = sent = new Sent();
            }

            sent.LastAt = now;
            if (sent.To.Add(recipient) && ++_sends > MaxSends)
            {
                Forget(_sent.Where(other => other.Value != sent).OrderBy(other => other.Value.LastAt).Select(other => other.Key).FirstOrDefault());
            }
        }
    }

    /// <summary>The last look at a match's line-ups; null if nobody has looked yet.</summary>
    public LineupCheck? LastLineupCheck(string matchId) => _lineupChecks.GetValueOrDefault(matchId);

    public void RecordLineupCheck(string matchId, LineupCheck check) => _lineupChecks[matchId] = check;

    /// <summary>Who may play in a match, or does; null if that hasn't been looked up.</summary>
    public MatchPlayers? PlayersOf(string matchId) => _players.GetValueOrDefault(matchId);

    public void RecordPlayers(string matchId, MatchPlayers players) => _players[matchId] = players;

    /// <summary>What is known of a match in play; null if it hasn't been looked at since the server started.</summary>
    public LiveMatchLog? LiveMatch(string matchId) => _liveMatches.GetValueOrDefault(matchId);

    /// <param name="alreadyHappened">Events from before the server was watching, which are no news any more.</param>
    /// <param name="sawKickoff">The match was seen in its first minutes, so its kickoff is news.</param>
    public LiveMatchLog StartLiveMatch(string matchId, IEnumerable<string> alreadyHappened, DateTimeOffset now, bool sawKickoff) =>
        _liveMatches[matchId] = new LiveMatchLog(now, alreadyHappened, sawKickoff);

    /// <summary>There is nobody to tell anything, so no match is looked at.</summary>
    public void LeaveLiveMatches()
    {
        foreach (var live in _liveMatches.Values)
        {
            live.IsBehind = true;
        }
    }

    public void ForgetOld(DateTimeOffset now)
    {
        lock (_lock)
        {
            foreach (var notification in _sent.Where(sent => now - sent.Value.LastAt > ForgetAfter).Select(sent => sent.Key).ToList())
            {
                Forget(notification);
            }
        }

        foreach (var (matchId, check) in _lineupChecks)
        {
            if (now - check.At > ForgetAfter)
            {
                _lineupChecks.TryRemove(matchId, out _);
            }
        }

        foreach (var (matchId, players) in _players)
        {
            if (now - players.At > ForgetAfter)
            {
                _players.TryRemove(matchId, out _);
            }
        }

        foreach (var (matchId, live) in _liveMatches)
        {
            if (now - live.StartedAt > ForgetAfter)
            {
                _liveMatches.TryRemove(matchId, out _);
            }
        }
    }

    private void Forget(string? notification)
    {
        if (notification is not null && _sent.Remove(notification, out var sent))
        {
            _sends -= sent.To.Count;
        }
    }

    /// <summary>To whom one notification went, and when it last went to anybody.</summary>
    private sealed class Sent
    {
        public HashSet<Guid> To { get; } = [];

        public DateTimeOffset LastAt { get; set; }
    }
}

/// <param name="Lineups">Null if they weren't there yet.</param>
public sealed record LineupCheck(DateTimeOffset At, MatchLineups? Lineups);

/// <summary>
/// Who may play in a match. It is what decides whether the match has to do with somebody who follows a player: never the
/// club the player was at when they were followed, so a transfer changes nothing.
/// </summary>
/// <param name="Ids">Both teams' squads, and only who is in the line-ups once there are any.</param>
/// <param name="IsComplete">Nobody can be missing. False if a squad couldn't be loaded, or isn't known.</param>
/// <param name="At">When that was looked up.</param>
public sealed record MatchPlayers(IReadOnlySet<string> Ids, bool FromLineups, bool IsComplete, DateTimeOffset At)
{
    public static MatchPlayers Of(MatchLineups lineups, DateTimeOffset now) =>
        new(lineups.All().Select(player => player.Id).ToHashSet(), FromLineups: true, IsComplete: true, now);
}

/// <summary>
/// A match in play as the notifier has seen it: when each of its events was first seen, so every event is news
/// only once and only for a while. Used by one notifier round at a time.
/// </summary>
public sealed class LiveMatchLog
{
    private readonly Dictionary<string, DateTimeOffset> _firstSeen = [];

    public LiveMatchLog(DateTimeOffset startedAt, IEnumerable<string> alreadyHappened, bool sawKickoff)
    {
        StartedAt = startedAt;
        SawKickoff = sawKickoff;
        foreach (var key in alreadyHappened)
        {
            _firstSeen[key] = DateTimeOffset.MinValue;
        }
    }

    /// <summary>When the notifier first saw the match in play.</summary>
    public DateTimeOffset StartedAt { get; }

    /// <summary>Rounds have gone by in which nobody wanted to hear about the match, so nobody looked what happened.</summary>
    public bool IsBehind { get; set; }

    /// <summary>The match was first seen in its opening minutes, so its kickoff is announced.</summary>
    public bool SawKickoff { get; }

    /// <summary>The final whistle was dealt with; nothing more is sent for this match.</summary>
    public bool Over { get; set; }

    /// <summary>The status in the previous round; null in the first.</summary>
    public MatchStatus? LastStatus { get; set; }

    /// <summary>The score in the previous round.</summary>
    public Score? LastScore { get; set; }

    /// <summary>When the match's events last said the same as the scoreboard, with every goal's scorer; null while they don't.</summary>
    public DateTimeOffset? SettledAt { get; set; }

    /// <summary>
    /// Since when the match's events have said something else than the scoreboard, or lack a goal of the score; null while
    /// they agree.
    /// </summary>
    public DateTimeOffset? BehindScoreSince { get; set; }

    /// <summary>When the match was seen going from play to half time; null if it wasn't (yet).</summary>
    public DateTimeOffset? HalfTimeAt { get; set; }

    /// <summary>When the match was seen going from half time back to play; null if it wasn't (yet).</summary>
    public DateTimeOffset? SecondHalfAt { get; set; }

    /// <summary>When the match was seen going from play to finished; null if it wasn't (yet).</summary>
    public DateTimeOffset? FullTimeAt { get; set; }

    /// <summary>
    /// The goals announced (or, after a restart, already scored), in order. As many per side as the score has
    /// goals: the score decides how many goals there are, the events only who scored them.
    /// </summary>
    public List<AnnouncedGoal> AnnouncedGoals { get; } = [];

    /// <summary>Announced goals the score took back, by the announced goal's key: the goal and when that was seen.</summary>
    public Dictionary<string, (AnnouncedGoal Goal, DateTimeOffset At)> DisallowedGoals { get; } = [];

    /// <summary>
    /// Goals and assists that were put down to somebody else after they had been announced, by what the announcement is
    /// called (<see cref="NotificationLog"/>).
    /// </summary>
    public Dictionary<string, CreditCorrection> Corrections { get; } = [];

    /// <summary>The cards players have been shown, by what the announcement is called.</summary>
    public Dictionary<string, ShownCard> Cards { get; } = [];

    /// <summary>Since when the score has had more goals for a side than its events name, per side.</summary>
    public Dictionary<TeamSide, DateTimeOffset> UnnamedGoalSince { get; } = [];

    private readonly Dictionary<TeamSide, int> _unnamedGoalSequence = [];

    /// <summary>Monotonically increasing key number per side so a goal after a VAR reversal never reuses an old key.</summary>
    public int NextUnnamedGoalNumber(TeamSide side)
    {
        var next = _unnamedGoalSequence.GetValueOrDefault(side) + 1;
        _unnamedGoalSequence[side] = next;
        return next;
    }

    /// <summary>When the event was first seen; now, if this is the first time.</summary>
    public DateTimeOffset FirstSeen(string eventKey, DateTimeOffset now)
    {
        if (!_firstSeen.TryGetValue(eventKey, out var seen))
        {
            _firstSeen[eventKey] = seen = now;
        }

        return seen;
    }

    /// <summary>It happened while nobody was watching: no news, whenever it is seen.</summary>
    public void TakeAsKnown(string eventKey) => _firstSeen.TryAdd(eventKey, DateTimeOffset.MinValue);
}

/// <summary>
/// A goal that has been announced. It stays the same goal whatever happens to the provider's entry: that may come later
/// than the goal, be replaced by another one, or name another scorer.
/// </summary>
/// <param name="key">The event key of its first entry; for a goal the score had before any entry, one of our own.</param>
/// <param name="newsSince">When it was first seen; null if that was before the server was watching.</param>
public sealed class AnnouncedGoal(string key, TeamSide side, DateTimeOffset? newsSince)
{
    public string Key => key;

    public TeamSide Side => side;

    public DateTimeOffset? NewsSince => newsSince;

    /// <summary>Who scored and when, as the provider last said; null while the score has the goal and no entry does.</summary>
    public MatchEvent? Entry { get; set; }

    /// <summary>The event key of that entry.</summary>
    public string? EntryKey { get; set; }
}

/// <param name="PlayerId">Who had been announced.</param>
/// <param name="Before">The goal as it was announced.</param>
/// <param name="After">As it is now.</param>
public sealed record CreditCorrection(AnnouncedGoal Goal, PlayerAlerts Alert, string PlayerId, MatchEvent Before, MatchEvent After, DateTimeOffset At);

/// <summary>A card a player has been shown.</summary>
public sealed class ShownCard(MatchEvent entry)
{
    public MatchEvent Entry => entry;

    /// <summary>Since when the provider hasn't had it any more; null while it is there.</summary>
    public DateTimeOffset? GoneSince { get; set; }
}
