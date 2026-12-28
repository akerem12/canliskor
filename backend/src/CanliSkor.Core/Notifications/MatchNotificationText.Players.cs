using System.Globalization;
using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Notifications;

/// <param name="Starting">Names of the reader's players in the starting eleven.</param>
/// <param name="Bench">Names of those among the substitutes.</param>
public sealed record LineupNews(IReadOnlyList<string> Starting, IReadOnlyList<string> Bench);

/// <param name="Value">Null for the man of the match, if his rating isn't wanted.</param>
public sealed record PlayerRatingNews(string Name, decimal? Value, bool IsBest);

/// <summary>
/// What followed players are notified with: the player in the title, the minute and the match in the body. A goal and a
/// red card have no text of their own, as the match's own notification says the same and names the player.
/// </summary>
public static partial class MatchNotificationText
{
    /// <summary>Ratings are about a match that is over; tomorrow nobody waits for them any more.</summary>
    public static readonly TimeSpan RatingTimeToLive = TimeSpan.FromHours(6);

    /// <summary>For somebody who follows players in the match, but not the match.</summary>
    /// <param name="icon">The crest of the player's team.</param>
    public static PushNotification PlayersInLineup(Match match, TimeSpan timeToLive, string language, string? icon, LineupNews players)
    {
        var tr = language == "tr";
        var (title, body) = players switch
        {
            { Starting: [var name], Bench: [] } => (tr ? $"📋 {name} İlk 11'de" : $"📋 {name} starts", Teams(match)),
            { Starting: [], Bench: [var name] } => (tr ? $"📋 {name} Yedek" : $"📋 {name} is on the bench", Teams(match)),
            _ => (tr ? "📋 Oyuncuların Kadroda" : "📋 Your players", $"{Teams(match)}\n{WhoPlays(players, language)}"),
        };

        // The same tag as the match's own: should the line-up change, or somebody start following it, one takes the other's place.
        return new PushNotification(title, body, $"{MatchUrl(match)}&tab=lineups", LineupsTag(match), timeToLive, icon);
    }

    /// <param name="goal">Names the assist provider.</param>
    /// <param name="score">The score right after it.</param>
    public static PushNotification Assist(Match match, MatchEvent goal, Score score, string key, string language)
    {
        var tr = language == "tr";
        return new PushNotification(
            $"🅰️ {(tr ? "Asist" : "Assist")}: {goal.RelatedPlayer}",
            $"{Scorer(goal, "", tr)} · {Scoreline(match, score, goal.Side)}",
            MatchUrl(match), $"{match.Id}:assist:{key}", LiveTimeToLive, TeamOf(match, goal.Side).LogoUrl)
        {
            WithoutScore = SomethingHappened(match, language),
        };
    }

    /// <summary>The goal or the assist belongs to somebody else after all: takes the place of what was sent, and says so.</summary>
    /// <param name="notTo">Who had been announced.</param>
    public static PushNotification Corrected(Match match, MatchEvent goal, bool isAssist, string notTo, string key, string language)
    {
        var tr = language == "tr";
        var who = isAssist ? goal.RelatedPlayer : goal.Player;
        var title = (isAssist, goal.Type == MatchEventType.OwnGoal) switch
        {
            (true, _) => tr ? $"✏️ Düzeltme: Asisti {who} yaptı" : $"✏️ Correction: assist by {who}",
            (_, true) => tr ? $"✏️ Düzeltme: {who} kendi kalesine attı" : $"✏️ Correction: own goal by {who}",
            _ => tr ? $"✏️ Düzeltme: Golü {who} attı" : $"✏️ Correction: goal by {who}",
        };

        return new PushNotification(
            title, $"{Minute(goal)}{(tr ? $"{notTo} değil" : $"not {notTo}")} · {Teams(match)}",
            MatchUrl(match), $"{match.Id}:{(isAssist ? "assist" : "event")}:{key}", LiveTimeToLive, TeamOf(match, goal.Side).LogoUrl);
    }

    public static PushNotification YellowCard(Match match, MatchEvent card, string language) => new(
        language == "tr" ? $"🟨 Sarı Kart: {card.Player}" : $"🟨 Yellow card: {card.Player}",
        $"{Minute(card)}{Teams(match)}", MatchUrl(match), $"{match.Id}:yellow:{card.PlayerId}", LiveTimeToLive, TeamOf(match, card.Side).LogoUrl);

    public static PushNotification CardTakenBack(Match match, MatchEvent card, string language)
    {
        var isRed = card.Type == MatchEventType.RedCard;
        var (title, what) = language == "tr"
            ? ($"↩️ Kart Geri Alındı: {card.Player}", isRed ? "kırmızı kart" : "sarı kart")
            : ($"↩️ Card taken back: {card.Player}", isRed ? "red card" : "yellow card");

        return new PushNotification(
            title, $"{Minute(card)}{what} · {Teams(match)}", MatchUrl(match), $"{match.Id}:no-card:{card.PlayerId}", LiveTimeToLive, TeamOf(match, card.Side).LogoUrl);
    }

    /// <param name="on">Who came on; null if the data source doesn't say.</param>
    /// <param name="off">Who went off; the same.</param>
    /// <param name="followsOn">The reader follows who came on.</param>
    /// <param name="followsOff">The reader follows who went off. One notification for both.</param>
    public static PushNotification Substitution(
        Match match, TeamSide side, string? clock, string? on, string? off, bool followsOn, bool followsOff, string language)
    {
        var tr = language == "tr";
        var (title, other) = (followsOn, followsOff) switch
        {
            (true, true) => (tr ? $"🔁 {on} Girdi, {off} Çıktı" : $"🔁 {on} on, {off} off", null),
            (true, _) => (tr ? $"🔼 Oyuna Girdi: {on}" : $"🔼 Coming on: {on}", off is null ? null : tr ? $"{off} çıktı" : $"for {off}"),
            _ => (tr ? $"🔽 Oyundan Çıktı: {off}" : $"🔽 Going off: {off}", on is null ? null : tr ? $"{on} girdi" : $"for {on}"),
        };
        var minute = string.IsNullOrEmpty(clock) ? "" : $"{clock} ";
        var body = other is null ? $"{minute}{Teams(match)}" : $"{minute}{other} · {Teams(match)}";

        return new PushNotification(title, body, MatchUrl(match), $"{match.Id}:sub:{on}:{off}", LiveTimeToLive, TeamOf(match, side).LogoUrl);
    }

    /// <summary>The final ratings of the reader's players, all of a match in one, and the man of the match if he is one of them.</summary>
    public static PushNotification Ratings(Match match, IReadOnlyList<PlayerRatingNews> players, string source, string language, string? icon)
    {
        var tr = language == "tr";
        // Not by culture: the server may run without any.
        string Number(decimal value) => value.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', tr ? ',' : '.');
        string Line(PlayerRatingNews player) => $"{(player.IsBest ? "🏆 " : "")}{player.Name}{(player.Value is { } value ? $" {Number(value)}" : "")}";

        var title = players switch
        {
            [{ IsBest: true } best] => $"🏆 {(tr ? "Maçın Oyuncusu" : "Man of the match")}: {Line(best with { IsBest = false })}",
            [var one] => $"⭐ {(tr ? "Maç Puanı" : "Match rating")}: {Line(one)}",
            _ => tr ? "⭐ Oyuncularının Maç Puanları" : "⭐ Your players' ratings",
        };
        PushNotification Text(string teams)
        {
            var about = $"{teams} · {(tr ? "Kaynak" : "Source")}: {source}";
            var body = players.Count == 1 ? about : $"{string.Join(" · ", players.Select(Line))}\n{about}";
            return new PushNotification(title, body, $"{MatchUrl(match)}&tab=lineups", $"{match.Id}:ratings", RatingTimeToLive, icon);
        }

        return Text(Scoreline(match, match.Score ?? new Score(0, 0))) with { WithoutScore = Text(Teams(match)) };
    }

    private static string WhoPlays(LineupNews players, string language)
    {
        var (starting, bench) = language == "tr" ? ("İlk 11", "Yedek") : ("Starting", "Bench");
        return string.Join(" · ", new[] { (starting, players.Starting), (bench, players.Bench) }
            .Where(part => part.Item2.Count > 0)
            .Select(part => $"{part.Item1}: {string.Join(", ", part.Item2)}"));
    }

    private static string LineupsTag(Match match) => $"{match.Id}:lineups";

    private static Team TeamOf(Match match, TeamSide side) => side == TeamSide.Home ? match.HomeTeam : match.AwayTeam;
}
