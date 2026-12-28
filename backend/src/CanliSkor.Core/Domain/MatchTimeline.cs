namespace CanliSkor.Core.Domain;

/// <summary>
/// What both teams did going forward and when: what the pressure chart, the shot map and expected goals are drawn from.
/// Nothing in it is estimated; what isn't known is missing.
/// </summary>
/// <param name="Actions">In match order.</param>
/// <param name="Seen">
/// For <see cref="TimelineSource.Observed"/>: the parts of the match in which somebody was looking, in order. Nothing is
/// known about the time between them. Empty for <see cref="TimelineSource.Commentary"/>, which has the whole match.
/// </param>
public sealed record MatchTimeline(TimelineSource Source, IReadOnlyList<MatchAction> Actions, IReadOnlyList<SeenSpan> Seen);

public enum TimelineSource
{
    /// <summary>The provider's own list of what happened, with the minute and, for shots, the place.</summary>
    Commentary,

    /// <summary>
    /// The provider only counts (shots, corners), so each is timed by when the count went up while we were looking:
    /// <see cref="Services.ObservedTimelines"/>. No players and no places.
    /// </summary>
    Observed,
}

/// <summary>From one match clock to another, e.g. "12'" to "45'+2'".</summary>
public sealed record SeenSpan(string From, string To);

/// <param name="Clock">Match minute as displayed, e.g. "57'" or "45'+2'".</param>
/// <param name="Side">The team going forward.</param>
/// <param name="Id">The provider's id. Null if we timed it ourselves.</param>
/// <param name="X">How far up the pitch a shot was taken, seen by the team that took it: 0 is its own goal line, 100 the opponent's. Null if unknown.</param>
/// <param name="Y">Where across the pitch: 0 is the shooting team's right touchline, 100 its left.</param>
/// <param name="ExpectedGoals">How likely such a shot is to go in, 0 to 1, by the provider's reckoning. Null if it doesn't say.</param>
public sealed record MatchAction(
    MatchActionType Type,
    TeamSide Side,
    string Clock,
    string? Id = null,
    string? Player = null,
    string? PlayerId = null,
    double? X = null,
    double? Y = null,
    bool IsPenalty = false,
    double? ExpectedGoals = null)
{
    public bool IsShot => Type != MatchActionType.Corner;
}

public enum MatchActionType
{
    Goal,
    ShotOnTarget,
    ShotOffTarget,
    ShotOnWoodwork,
    ShotBlocked,

    /// <summary>One that wasn't on target; more isn't known.</summary>
    OtherShot,
    Corner,
}
