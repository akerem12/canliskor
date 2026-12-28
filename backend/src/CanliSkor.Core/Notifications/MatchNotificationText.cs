using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// The words of the notifications, in the subscriber's language: short, the match in the title, the minute and
/// the player in the body. The score is in the title only for a goal, a goal taken back, half-time, the second
/// half's start and full-time. A goal is the bare score, the scorers' side in brackets ("Home [1] - 0 Away"), over
/// "⚽ minute scorer", with the scoring team's crest. A goal taken back is the plain score over "❌ Gol İptal". They are written here and not in the browser because they are shown while the site is
/// closed. Team names are the provider's (English) spelling.
/// <para>
/// Whatever gives the score away has a <see cref="PushNotification.WithoutScore"/>, for devices that hide scores.
/// </para>
/// </summary>
public static partial class MatchNotificationText
{
    /// <summary>A goal or a card is old news after this; a phone that was off that long isn't sent it any more.</summary>
    public static readonly TimeSpan LiveTimeToLive = TimeSpan.FromMinutes(15);

    /// <param name="icon">The crest to show: the subscriber's own team's, if it plays.</param>
    public static PushNotification KickoffReminder(Match match, TimeSpan untilKickoff, string language, string? icon)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(untilKickoff.TotalMinutes));
        var title = language == "tr"
            ? $"⏰ Maça {minutes} Dakika Kaldı"
            : $"⏰ Kick-off in {minutes} {(minutes == 1 ? "minute" : "minutes")}";

        return new PushNotification(title, Teams(match), MatchUrl(match), $"{match.Id}:reminder", untilKickoff, icon);
    }

    /// <param name="players">The reader's own players, if they follow any in this match: one notification instead of two.</param>
    public static PushNotification LineupsAnnounced(
        Match match, TimeSpan untilKickoff, string language, string? icon, LineupNews? players = null)
    {
        var title = language == "tr" ? "📋 İlk 11'ler Açıklandı" : "📋 Line-ups are out";
        var body = players is null ? Teams(match) : $"{Teams(match)}\n{WhoPlays(players, language)}";

        return new PushNotification(title, body, $"{MatchUrl(match)}&tab=lineups", LineupsTag(match), untilKickoff, icon);
    }

    public static PushNotification Kickoff(Match match, string language, string? icon)
    {
        var (title, body) = language == "tr"
            ? ($"Maç Başladı: {Teams(match)}", "Karşılaşmada ilk düdük çaldı.")
            : ($"Kick-off: {Teams(match)}", "The match is under way.");

        return new PushNotification(title, body, MatchUrl(match), $"{match.Id}:kickoff", LiveTimeToLive, icon);
    }

    public static PushNotification HalfTime(Match match, string language, string? icon)
    {
        var (title, body) = language == "tr" ? ("Devre Arası", "İlk yarı sona erdi.") : ("Half-time", "The first half is over.");
        return WithScore(match, title, body, "half-time", icon);
    }

    public static PushNotification SecondHalf(Match match, string language, string? icon)
    {
        var (title, body) = language == "tr"
            ? ("İkinci Yarı Başladı", "Karşılaşmada ikinci yarı başladı.")
            : ("Second half", "The second half is under way.");
        return WithScore(match, title, body, "second-half", icon);
    }

    public static PushNotification FullTime(Match match, string language, string? icon)
    {
        var (title, body) = language == "tr" ? ("Maç Sonu", "Karşılaşma sona erdi.") : ("Full-time", "The match is over.");
        return WithScore(match, title, body, "full-time", icon);
    }

    /// <summary>"Half-time: Home 1 - 0 Away"; for whoever hides scores "Half-time: Home - Away".</summary>
    private static PushNotification WithScore(Match match, string moment, string body, string tag, string? icon)
    {
        PushNotification Text(string teams) => new($"{moment}: {teams}", body, MatchUrl(match), $"{match.Id}:{tag}", LiveTimeToLive, icon);
        return Text(Scoreline(match, match.Score ?? new Score(0, 0))) with { WithoutScore = Text(Teams(match)) };
    }

    /// <summary>
    /// What whoever hides scores gets instead of a goal, a penalty or a red card: neither what it was nor whose, so
    /// without the crest, too. Each takes the last one's place: how many there were would tell something as well.
    /// </summary>
    private static PushNotification SomethingHappened(Match match, string language) => new(
        Teams(match), language == "tr" ? "Maçta yeni bir gelişme var. Görmek için dokun." : "Something happened in the match. Tap to see it.",
        MatchUrl(match), $"{match.Id}:news", LiveTimeToLive);

    /// <summary>A goal, a penalty given, missed or taken back, or a red card, with the crest of the team it is about.</summary>
    /// <param name="score">The score right after the event; shown for goals only.</param>
    /// <param name="key">Tells the event apart from the others of the match (see <see cref="MatchNotifier"/>).</param>
    /// <param name="assistBy">Who set the goal up, for a reader who follows them.</param>
    /// <returns>Null for events that aren't notified (yellow cards, substitutions).</returns>
    public static PushNotification? Event(Match match, MatchEvent matchEvent, Score score, string key, string language, string? assistBy = null)
    {
        var tr = language == "tr";
        var team = matchEvent.Side == TeamSide.Home ? match.HomeTeam : match.AwayTeam;
        var scoreline = Scoreline(match, score, matchEvent.Side);
        var teams = Teams(match);

        (string Title, string Body)? text = matchEvent.Type switch
        {
            MatchEventType.Goal => (scoreline, assistBy is null
                ? Scorer(matchEvent, "", tr)
                : $"{Scorer(matchEvent, "", tr)} · {(tr ? "Asist" : "Assist")}: {assistBy}"),
            MatchEventType.PenaltyGoal => (scoreline, Scorer(matchEvent, tr ? " (P)" : " (pen)", tr)),
            // Counted for the team it helps (its crest is shown), but scored by a player of the other one.
            MatchEventType.OwnGoal => (scoreline, Scorer(matchEvent, tr ? " (K.K.)" : " (OG)", tr)),
            MatchEventType.PenaltyMissed => (tr ? $"❌ Penaltı Kaçtı! {teams}" : $"❌ Penalty missed! {teams}", Who(matchEvent, team)),
            MatchEventType.RedCard => (tr ? $"🟥 Kırmızı Kart! {teams}" : $"🟥 Red card! {teams}", Who(matchEvent, team)),
            MatchEventType.PenaltyAwarded => (tr ? $"⚠️ Penaltı! {teams}" : $"⚠️ Penalty! {teams}",
                tr ? $"{Minute(matchEvent)}{team.ShortName} penaltı kazandı" : $"{Minute(matchEvent)}Penalty to {team.ShortName}"),
            MatchEventType.PenaltyCancelled => (tr ? $"🚫 Penaltı İptal! {teams}" : $"🚫 Penalty cancelled! {teams}",
                tr ? $"{Minute(matchEvent)}VAR, {team.ShortName} lehine verilen penaltıyı iptal etti" : $"{Minute(matchEvent)}VAR takes back {team.ShortName}'s penalty"),
            _ => null,
        };

        return text is { } t
            ? new PushNotification(t.Title, t.Body, MatchUrl(match), $"{match.Id}:event:{key}", LiveTimeToLive, team.LogoUrl)
            {
                WithoutScore = SomethingHappened(match, language),
            }
            : null;
    }

    /// <summary>A goal that was announced and then taken back (VAR, offside): the plain score without it, and whose goal it was.</summary>
    /// <param name="side">The team the goal counted for.</param>
    /// <param name="goal">The goal as it was announced; null if it was announced without its scorer.</param>
    /// <param name="score">The score now, without it.</param>
    public static PushNotification GoalDisallowed(Match match, TeamSide side, MatchEvent? goal, Score score, string key, string language)
    {
        var tr = language == "tr";
        var team = side == TeamSide.Home ? match.HomeTeam : match.AwayTeam;
        var disallowed = tr ? "❌ Gol İptal" : "❌ Goal disallowed";
        var body = goal?.Player is null ? disallowed : $"{disallowed} · {Minute(goal)}{goal.Player}";

        return new PushNotification(Scoreline(match, score), body, MatchUrl(match), $"{match.Id}:disallowed:{key}", LiveTimeToLive, team.LogoUrl)
        {
            WithoutScore = SomethingHappened(match, language),
        };
    }

    /// <summary>A goal the score shows but the provider hasn't said who scored.</summary>
    public static PushNotification GoalWithoutScorer(Match match, TeamSide side, Score score, string key, string language)
    {
        var team = side == TeamSide.Home ? match.HomeTeam : match.AwayTeam;
        var body = language == "tr" ? "⚽ Gol" : "⚽ Goal";

        return new PushNotification(Scoreline(match, score, side), body, MatchUrl(match), $"{match.Id}:event:{key}", LiveTimeToLive, team.LogoUrl)
        {
            WithoutScore = SomethingHappened(match, language),
        };
    }

    /// <summary>"⚽ 34' Victor Osimhen (P)": no team, the crest says that. "⚽ 34'" or "⚽ Gol" while the scorer isn't known.</summary>
    private static string Scorer(MatchEvent goal, string suffix, bool tr) =>
        goal.Player is not null ? $"⚽ {Minute(goal)}{goal.Player}{suffix}"
        : string.IsNullOrEmpty(goal.Clock) ? (tr ? "⚽ Gol" : "⚽ Goal")
        : $"⚽ {goal.Clock}";

    /// <summary>"57' Mauro Icardi (Galatasaray)"; just the team if the player isn't known.</summary>
    private static string Who(MatchEvent matchEvent, Team team) =>
        matchEvent.Player is null ? $"{Minute(matchEvent)}{team.ShortName}" : $"{Minute(matchEvent)}{matchEvent.Player} ({team.ShortName})";

    // The provider's clock already ends in "'", e.g. "57'" or "45'+2'".
    private static string Minute(MatchEvent matchEvent) => string.IsNullOrEmpty(matchEvent.Clock) ? "" : $"{matchEvent.Clock} ";

    private static string Teams(Match match) => $"{match.HomeTeam.ShortName} - {match.AwayTeam.ShortName}";

    /// <param name="scored">The side that just scored: its goals are put in brackets, "Home [1] - 0 Away".</param>
    private static string Scoreline(Match match, Score score, TeamSide? scored = null)
    {
        var home = scored == TeamSide.Home ? $"[{score.Home}]" : $"{score.Home}";
        var away = scored == TeamSide.Away ? $"[{score.Away}]" : $"{score.Away}";
        return $"{match.HomeTeam.ShortName} {home} - {away} {match.AwayTeam.ShortName}";
    }

    // The same address the site itself gives a match page (frontend/src/route.ts).
    private static string MatchUrl(Match match) =>
        $"/?league={Uri.EscapeDataString(match.LeagueCode)}&match={Uri.EscapeDataString(match.Id)}";
}
