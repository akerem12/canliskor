using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// What followed players are notified with. Whether a match has to do with a player goes by who is in its line-ups, and
/// before there are any by who is in the two squads, so it doesn't matter which club or national team that is.
/// </summary>
public sealed partial class MatchNotifier
{
    /// <summary>
    /// Whoever only follows players hears of a card or a substitution within this time. A goal doesn't wait for it: it
    /// changes the scoreboard, and then the match is looked at right away.
    /// </summary>
    public static readonly TimeSpan PlayerRhythm = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How many matches a round looks up only to know who plays in them, so ten kick-offs at once don't hold up a goal.
    /// </summary>
    internal const int MaxPlayerLooksPerRound = 4;

    /// <summary>A match in play without line-ups is looked at again after this long...</summary>
    internal static readonly TimeSpan LineupRetry = TimeSpan.FromMinutes(5);

    /// <summary>...until this long after its kickoff.</summary>
    internal static readonly TimeSpan LineupPatience = TimeSpan.FromMinutes(30);

    /// <summary>A squad that couldn't be loaded is tried again after this long.</summary>
    internal static readonly TimeSpan SquadRetry = TimeSpan.FromMinutes(10);

    /// <summary>
    /// A card the provider doesn't have any more counts as taken back after this long: its entries come and go.
    /// </summary>
    public static readonly TimeSpan CardGoneFor = TimeSpan.FromMinutes(2);

    private const PlayerAlerts InLineup = PlayerAlerts.Start | PlayerAlerts.Bench;

    /// <summary>The ratings come after the match and are <see cref="PlayerRatingNotifier"/>'s.</summary>
    private const PlayerAlerts InMatch = PlayerAlerts.All & ~(PlayerAlerts.Rating | PlayerAlerts.Best);

    private int _looksLeft;

    private bool HasFollowedPlayers(Match match) =>
        log.PlayersOf(match.Id) is { } players && subscribers.AnyoneWants(InMatch, players.Ids, match);

    /// <summary>The scoreboard shows something the last round didn't know.</summary>
    private bool HasNews(Match match) => log.LiveMatch(match.Id) is { } live && (live.LastStatus != match.Status || live.LastScore != match.Score);

    /// <summary>For a match nobody follows but for its players: not in every round, unless there is something to find out.</summary>
    private bool IsDueForPlayers(Match match, DateTimeOffset now) =>
        log.LiveMatch(match.Id) is not { SettledAt: { } settledAt, IsBehind: false } || HasNews(match) || now - settledAt >= PlayerRhythm;

    /// <summary>Before the line-ups are out: whether a followed player is in one of the squads.</summary>
    private async Task<bool> MayFollowedPlayersPlayAsync(Match match, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!subscribers.AnyPlayerFollowed)
        {
            return false;
        }

        var players = log.PlayersOf(match.Id);
        if ((players is null || (!players.IsComplete && now - players.At >= SquadRetry)) && _looksLeft > 0)
        {
            _looksLeft--;
            var squads = await Task.WhenAll(new[] { match.HomeTeam, match.AwayTeam }.Select(team => leagues.GetRosterAsync(match.LeagueCode, team.Id, cancellationToken)));
            players = new MatchPlayers(
                squads.SelectMany(squad => squad ?? []).ToHashSet(), FromLineups: false, IsComplete: squads.All(squad => squad is { Count: > 0 }), now);
            log.RecordPlayers(match.Id, players);
        }

        return players is not null && subscribers.AnyoneWants(InLineup, players.Ids, match);
    }

    /// <summary>
    /// The squads can be behind: a player bought yesterday, or called up this morning. So every match is looked at once when it is
    /// on, whoever plays, as long as anybody follows any player.
    /// </summary>
    private async Task LookWhoPlaysAsync(Match match, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!subscribers.AnyPlayerFollowed || !match.Status.IsInPlay() || _looksLeft == 0)
        {
            return;
        }

        var known = log.PlayersOf(match.Id);
        var last = log.LastLineupCheck(match.Id);
        var isLate = now - match.KickoffUtc > LineupPatience;
        if (known is { FromLineups: true } || (last?.At >= match.KickoffUtc && (isLate || now - last.At < LineupRetry)))
        {
            return;
        }

        _looksLeft--;
        var lineups = (await DetailAsync(match, cancellationToken))?.Lineups;
        log.RecordLineupCheck(match.Id, new LineupCheck(now, lineups));
        if (lineups is not null)
        {
            log.RecordPlayers(match.Id, MatchPlayers.Of(lineups, now));
        }
    }

    /// <param name="waiting">Those who follow the match and haven't been told yet.</param>
    private Task TellLineupsAsync(
        Match match, MatchLineups lineups, IReadOnlyList<PushSubscriber> waiting, TimeSpan timeToLive, DateTimeOffset now, CancellationToken cancellationToken)
    {
        return TellAsync(match, LineupsKey(match), waiting, InLineups(match, lineups), Write, now, cancellationToken);

        PushNotification Write(Told told)
        {
            IReadOnlyList<string> Names(PlayerAlerts alert) => [.. told.Players.Where(player => player.Alert == alert).Select(player => player.Name)];
            var players = told.Players.Count == 0 ? null : new LineupNews(Names(PlayerAlerts.Start), Names(PlayerAlerts.Bench));
            return told.ForMatch
                ? MatchNotificationText.LineupsAnnounced(match, timeToLive, told.Language, CrestFor(told.Subscriber, match), players)
                : MatchNotificationText.PlayersInLineup(match, timeToLive, told.Language, CrestOf(match, told.Players[0].Side), players!);
        }
    }

    /// <summary>Everybody in the line-ups, each called by where they are: somebody moved to the bench late is news once more.</summary>
    private List<PlayerNews> InLineups(Match match, MatchLineups lineups)
    {
        if (!subscribers.AnyPlayerFollowed)
        {
            return [];
        }

        IEnumerable<PlayerNews> Of(TeamLineup lineup, TeamSide side) => lineup.Rows.SelectMany(row => row).Select(player => News(player, PlayerAlerts.Start))
            .Concat(lineup.Bench.Select(player => News(player, PlayerAlerts.Bench)))
            .Select(news => news with { Side = side });
        PlayerNews News(LineupPlayer player, PlayerAlerts alert) => new(KeyOf(match, player.Id, alert), player.Id, player.Name, alert);

        return [.. Of(lineups.Home, TeamSide.Home), .. Of(lineups.Away, TeamSide.Away)];
    }

    /// <summary>What a match in play brings besides goals and red cards: who started, substitutions, corrections, cards taken back.</summary>
    /// <param name="isNews">Whether something by this name was first seen just now; nothing is in the first look at a match under way.</param>
    private async Task NotifyPlayersAsync(
        Match match, MatchDetail detail, LiveMatchLog live, Func<string, bool> isNews, DateTimeOffset now, bool silently, CancellationToken cancellationToken)
    {
        // Mostly told before the match. Here for line-ups that came late, and whoever changed places since.
        if (!silently && live.SawKickoff && now - live.StartedAt <= EventNewsFor && detail.Lineups is { } lineups)
        {
            await TellLineupsAsync(match, lineups, [], MatchNotificationText.LiveTimeToLive, now, cancellationToken);
        }

        foreach (var (side, clock, on, off) in Substitutions(detail))
        {
            PlayerNews? News((string? Id, string Name)? player, PlayerAlerts alert) =>
                player is { Id: { } id } && isNews(KeyOf(match, id, alert)) ? new PlayerNews(KeyOf(match, id, alert), id, player.Value.Name, alert, side) : null;

            await TellAsync(
                match, null, [], [.. new[] { News(on, PlayerAlerts.On), News(off, PlayerAlerts.Off) }.OfType<PlayerNews>()],
                told => MatchNotificationText.Substitution(
                    match, side, clock, on?.Name, off?.Name, told.Of(PlayerAlerts.On) is not null, told.Of(PlayerAlerts.Off) is not null, told.Language),
                now, cancellationToken);
        }

        if (silently)
        {
            return;
        }

        foreach (var (key, correction) in live.Corrections.Where(entry => now - entry.Value.At <= EventNewsFor))
        {
            var (goal, alert, playerId, before, after, _) = correction;
            var isAssist = alert == PlayerAlerts.Assist;
            // Whoever follows both is told about the right one, in the same place on the screen. An own goal isn't told.
            var right = isAssist ? after.RelatedPlayerId : after.Type == MatchEventType.OwnGoal ? null : after.PlayerId;
            // Whoever hides scores was never told whose it was.
            var recipients = subscribers.FollowersOf(playerId, alert, match)
                .Where(s => !s.HideScores && log.WasSent(key, s.Id) && (right is null || !s.Wants(alert, right, match)));
            await SendAsync($"corrected:{key}", recipients,
                s => MatchNotificationText.Corrected(match, after, isAssist, (isAssist ? before.RelatedPlayer : before.Player)!, goal.Key, s.Language), now, cancellationToken);
        }

        foreach (var (key, card) in live.Cards)
        {
            if (IsStillShown(detail, card.Entry))
            {
                card.GoneSince = null;
                continue;
            }

            card.GoneSince ??= now;
            if (now - card.GoneSince is { } gone && gone >= CardGoneFor && gone <= CardGoneFor + EventNewsFor)
            {
                await SendAsync($"taken-back:{key}", subscribers.FollowersOf(card.Entry.PlayerId!, PlayerAlerts.Card, match).Where(s => log.WasSent(key, s.Id)),
                    s => MatchNotificationText.CardTakenBack(match, card.Entry, s.Language), now, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Who came on for whom, from the events; and from the line-ups whoever has no entry there. Each player comes on and
    /// goes off once at most, so it doesn't matter where it was seen first.
    /// </summary>
    private static List<(TeamSide Side, string? Clock, (string? Id, string Name)? On, (string? Id, string Name)? Off)> Substitutions(MatchDetail detail)
    {
        var all = detail.Events.Where(e => e.Type == MatchEventType.Substitution).Select(e => (
            e.Side, (string?)e.Clock,
            e.Player is null ? null : ((string?, string)?)(e.PlayerId, e.Player),
            e.RelatedPlayer is null ? null : ((string?, string)?)(e.RelatedPlayerId, e.RelatedPlayer))).ToList();
        var on = all.Select(sub => sub.Item3?.Item1).ToHashSet();
        var off = all.Select(sub => sub.Item4?.Item1).ToHashSet();
        foreach (var (lineup, side) in new[] { (detail.Lineups?.Home, TeamSide.Home), (detail.Lineups?.Away, TeamSide.Away) })
        {
            foreach (var player in lineup?.All() ?? [])
            {
                if (player.CameOnAt is not null && !on.Contains(player.Id))
                {
                    all.Add((side, player.CameOnAt, (player.Id, player.Name), null));
                }

                if (player.WentOffAt is not null && !off.Contains(player.Id))
                {
                    all.Add((side, player.WentOffAt, null, (player.Id, player.Name)));
                }
            }
        }

        return all;
    }

    /// <summary>To whom a goal belongs: whoever scored it, unless it was an own goal, and whoever set it up.</summary>
    private static IEnumerable<PlayerNews> Credits(Match match, AnnouncedGoal goal, MatchEvent entry)
    {
        if (entry is { PlayerId: { } scorer, Player: { } name } && entry.Type != MatchEventType.OwnGoal)
        {
            yield return new PlayerNews($"{KeyOf(match, scorer, PlayerAlerts.Goal)}:{goal.Key}", scorer, name, PlayerAlerts.Goal, entry.Side);
        }

        if (entry is { Type: MatchEventType.Goal, RelatedPlayerId: { } assister, RelatedPlayer: { } assisterName })
        {
            yield return new PlayerNews($"{KeyOf(match, assister, PlayerAlerts.Assist)}:{goal.Key}", assister, assisterName, PlayerAlerts.Assist, entry.Side);
        }
    }

    /// <summary>
    /// Remembers whom the goal was put down to before its entry said somebody else. An entry that names nobody any more says
    /// nothing: names come and go.
    /// </summary>
    private static void NoteCorrections(Match match, LiveMatchLog live, AnnouncedGoal goal, MatchEvent entry, DateTimeOffset now, bool silently)
    {
        if (goal.Entry is not { } before || silently)
        {
            return;
        }

        var credits = Credits(match, goal, entry).ToList();
        foreach (var credit in credits)
        {
            live.Corrections.Remove(credit.Key);
        }

        foreach (var old in Credits(match, goal, before).Where(old => credits.All(credit => credit.Key != old.Key)))
        {
            if ((old.Alert == PlayerAlerts.Goal ? entry.PlayerId : entry.RelatedPlayerId) is not null)
            {
                live.Corrections[old.Key] = new CreditCorrection(goal, old.Alert, old.PlayerId, before, entry, now);
            }
        }
    }

    /// <summary>Who was told that the goal was their player's, or their player's assist, and has to hear that it doesn't count.</summary>
    private IEnumerable<PushSubscriber> ToldOf(Match match, AnnouncedGoal goal) => goal.Entry is not { } entry ? [] :
        Credits(match, goal, entry).SelectMany(credit => subscribers.FollowersOf(credit.PlayerId, credit.Alert, match)
            // After a restart nobody knows who was told of a goal from before it.
            .Where(s => goal.NewsSince is null || log.WasSent(credit.Key, s.Id)));

    /// <summary>
    /// A player's yellow or red card. One of each at most: a second yellow one is told as the red one it means.
    /// </summary>
    private static PlayerNews? CardOf(Match match, LiveMatchLog live, MatchEvent entry)
    {
        if (entry is not { Type: MatchEventType.YellowCard or MatchEventType.RedCard, PlayerId: { } id, Player: { } name })
        {
            return null;
        }

        var key = $"{KeyOf(match, id, PlayerAlerts.Card)}:{entry.Type}";
        live.Cards.TryAdd(key, new ShownCard(entry));
        return new PlayerNews(key, id, name, PlayerAlerts.Card, entry.Side);
    }

    /// <summary>
    /// Whether the player still has the card, by the events or by the player's own numbers. A yellow one made a red one
    /// isn't gone, and a match without any events is a gap in the data.
    /// </summary>
    private static bool IsStillShown(MatchDetail detail, MatchEvent card)
    {
        var isYellow = card.Type == MatchEventType.YellowCard;
        return detail.Events.Count == 0
            || detail.Events.Any(e => e.PlayerId == card.PlayerId && (e.Type == card.Type || (isYellow && e.Type == MatchEventType.RedCard)))
            || detail.Lineups?.All().FirstOrDefault(player => player.Id == card.PlayerId) is not { } player
            || (isYellow ? player.Stats.YellowCards > 0 : player.Stats.RedCards > 0 || player.SentOffAt is not null);
    }

    private static string KeyOf(Match match, string playerId, PlayerAlerts alert) => $"player:{match.Id}:{playerId}:{alert}";

    private static string? CrestOf(Match match, TeamSide side) => (side == TeamSide.Home ? match.HomeTeam : match.AwayTeam).LogoUrl;

    /// <summary>What something that happened is for one player.</summary>
    /// <param name="Key">What it is called in the <see cref="NotificationLog"/>.</param>
    private sealed record PlayerNews(string Key, string PlayerId, string Name, PlayerAlerts Alert, TeamSide Side = TeamSide.Home);

    /// <summary>Somebody who is about to be told something, and why.</summary>
    /// <param name="matchNotification">What it is called for those who follow the match; null if that isn't the reason.</param>
    private sealed class Told(PushSubscriber subscriber, string? matchNotification)
    {
        public PushSubscriber Subscriber => subscriber;

        public string Language => subscriber.Language;

        public bool ForMatch => matchNotification is not null;

        /// <summary>The players they follow that it is about.</summary>
        public List<PlayerNews> Players { get; } = [];

        public IEnumerable<string> Notifications => Players.Select(player => player.Key).Concat(matchNotification is null ? [] : [matchNotification]);

        public PlayerNews? Of(PlayerAlerts alert) => Players.Find(player => player.Alert == alert);
    }
}
