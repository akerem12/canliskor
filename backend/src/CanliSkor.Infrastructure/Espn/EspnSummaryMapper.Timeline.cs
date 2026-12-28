using GeneratedRegexAttribute = System.Text.RegularExpressions.GeneratedRegexAttribute;
using Regex = System.Text.RegularExpressions.Regex;
using RegexOptions = System.Text.RegularExpressions.RegexOptions;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Espn.Dtos;

namespace CanliSkor.Infrastructure.Espn;

internal static partial class EspnSummaryMapper
{
    private const int PenaltyShootout = 5;

    /// <summary>
    /// Shots and corners from the written commentary. For some leagues (the Süper Lig) ESPN only writes down goals, cards
    /// and substitutions, and gives no places; these have no timeline here, because one of goals alone would look as if
    /// nothing else had happened.
    /// </summary>
    private static MatchTimeline? MapTimeline(EspnSummaryResponse response, Match match, Func<EspnAthlete?, bool> isGoalkeeper)
    {
        // The commentary names its players without their ids. Two of the same name can't be told apart.
        var playerIds = (response.Rosters ?? [])
            .SelectMany(roster => roster.Roster ?? [])
            .Where(entry => !string.IsNullOrEmpty(entry.Athlete?.Id) && !string.IsNullOrEmpty(entry.Athlete.DisplayName))
            .GroupBy(entry => Plain(entry.Athlete!.DisplayName!), entry => entry.Athlete!.Id!)
            .Where(sameName => sameName.Distinct().Count() == 1)
            .ToDictionary(sameName => sameName.Key, sameName => sameName.First());

        var actions = (response.Commentary ?? [])
            .Select(line => PlayOf(line, match))
            .OfType<EspnCommentaryPlay>()
            .Where(play => play.Period?.Number != PenaltyShootout)
            .OrderBy(play => play.Period?.Number ?? 0)
            .ThenBy(play => play.Clock?.Value ?? 0)
            .Select(play => MapAction(play, match, isGoalkeeper, playerIds))
            .OfType<MatchAction>()
            .ToList();

        return actions.Exists(action => action.Type == MatchActionType.Corner || action.X is not null)
            ? new MatchTimeline(TimelineSource.Commentary, actions, [])
            : null;
    }

    /// <summary>
    /// A line's play, by what its sentence says. In matches before June 2026 the play itself is often missing (corners), of
    /// the wrong type (a saved shot as a blocked one) or the other team's, while the sentences have always been the same few.
    /// </summary>
    private static EspnCommentaryPlay? PlayOf(EspnCommentary line, Match match)
    {
        if (ActionPattern().Match(line.Text ?? "") is not { Success: true } told)
        {
            return line.Play;
        }

        var type = new EspnKeyEventType(told.Groups["what"].Value switch
        {
            "Corner," => "corner-awarded",
            "Attempt saved." => "shot-on-target",
            "Attempt blocked." => "shot-blocked",
            _ => "shot-off-target",
        });
        var side = LooseSideOf(told.Groups["team"].Value, match);
        var team = side switch
        {
            TeamSide.Home => new EspnCommentaryTeam(match.HomeTeam.Name),
            TeamSide.Away => new EspnCommentaryTeam(match.AwayTeam.Name),
            _ => null,
        };
        if (line.Play is { } play)
        {
            return play with { Type = type, Team = team ?? play.Team };
        }

        if (team is null || MatchClock.Parse(line.Time?.DisplayValue) is not { } at)
        {
            return null;
        }

        var player = told.Groups["player"] is { Success: true } name ? new EspnParticipant(new EspnAthlete(name.Value)) : null;
        return new EspnCommentaryPlay(null, type, line.Time, team, player is null ? null : [player], new EspnPeriod(at.Half + 1));
    }

    /// <summary>"Corner, Arsenal. Conceded by ..." and "Attempt saved. Bukayo Saka (Arsenal) left footed shot ...".</summary>
    [GeneratedRegex(@"^(?:(?<what>Corner,)\s+(?<team>.+?)\. Conceded by|(?<what>Attempt (?:saved|blocked|missed)\.) (?<player>.+?) \((?<team>[^)]+)\))", RegexOptions.ExplicitCapture)]
    private static partial Regex ActionPattern();

    private static MatchAction? MapAction(
        EspnCommentaryPlay play, Match match, Func<EspnAthlete?, bool> isGoalkeeper, Dictionary<string, string> playerIds)
    {
        var slug = play.Type?.Type;
        MatchActionType? type = slug switch
        {
            "corner-awarded" => MatchActionType.Corner,
            "shot-on-target" or "penalty---saved" => MatchActionType.ShotOnTarget,
            "shot-off-target" or "penalty---missed" => MatchActionType.ShotOffTarget,
            "shot-hit-woodwork" or "penalty---hit-woodwork" => MatchActionType.ShotOnWoodwork,
            "shot-blocked" => MatchActionType.ShotBlocked,
            "penalty---scored" => MatchActionType.Goal,
            // "goal", "goal---header", ... An own goal is nobody's shot.
            _ when slug?.StartsWith("goal", StringComparison.Ordinal) == true => MatchActionType.Goal,
            _ => null,
        };
        if (type is null || SideOf(play.Team?.DisplayName, match) is not { } side || string.IsNullOrEmpty(play.Clock?.DisplayValue))
        {
            return null;
        }

        // A saved penalty is sometimes filed under the goalkeeper who saved it, the place then being his.
        var missedPenalty = MapMissedPenalty(play, match, isGoalkeeper);
        var isTheirs = missedPenalty is null || missedPenalty.Side == side;
        var player = missedPenalty is null ? play.Participants?.ElementAtOrDefault(0)?.Athlete?.DisplayName : missedPenalty.Player;
        var isShot = type != MatchActionType.Corner;
        var hasPlace = isShot && isTheirs && play is { FieldPositionX: > 0 and <= 100, FieldPositionY: >= 0 and <= 100 };

        return new MatchAction(
            type.Value,
            missedPenalty?.Side ?? side,
            play.Clock.DisplayValue,
            Id: isShot && !string.IsNullOrEmpty(play.Id) ? play.Id : null,
            Player: isShot ? Text(player) : null,
            PlayerId: isShot && player is not null ? playerIds.GetValueOrDefault(Plain(player)) : null,
            X: hasPlace ? play.FieldPositionX : null,
            Y: hasPlace ? play.FieldPositionY : null,
            IsPenalty: slug!.StartsWith("penalty", StringComparison.Ordinal));
    }
}
