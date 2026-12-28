namespace CanliSkor.Core.Domain;

/// <summary>Which side was on top, minute by minute, worked out by <see cref="Services.AttackMomentum"/>.</summary>
/// <param name="Halves">As many as have been begun: two, or four with extra time.</param>
/// <param name="Actions">Everything that went into it, in match order.</param>
/// <param name="HasPossession">Whether the ball counts too. It only does where we were looking at the scoreboard.</param>
public sealed record MatchMomentum(
    TimelineSource Source, IReadOnlyList<MomentumHalf> Halves, IReadOnlyList<MatchAction> Actions, bool HasPossession);

/// <param name="After">The last minute before it: 0, 45, 90 or 105.</param>
/// <param name="Regular">Its minutes without added time: 45, or 15 in extra time.</param>
/// <param name="Home">
/// One value for each minute so far, added time included. Null where nobody was looking: that nothing is known isn't the
/// same as nothing having happened.
/// </param>
/// <param name="Away">As many as <paramref name="Home"/>, unknown at the same places.</param>
public sealed record MomentumHalf(int After, int Regular, IReadOnlyList<double?> Home, IReadOnlyList<double?> Away);
