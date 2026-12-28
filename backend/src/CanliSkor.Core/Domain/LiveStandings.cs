namespace CanliSkor.Core.Domain;

/// <summary>A league table as it would be if the matches in play ended now.</summary>
/// <param name="Groups">Only those with a match that moves something.</param>
/// <param name="Counted">In play, or over but not in the official table yet.</param>
/// <param name="NotCounted">
/// Matches that belong to the table but aren't in it here: from the official table it can't be told for certain whether
/// it has them already.
/// </param>
public sealed record LiveStandings(IReadOnlyList<LiveStandingsGroup> Groups, IReadOnlyList<Match> Counted, IReadOnlyList<Match> NotCounted);

/// <param name="Name">As in <see cref="StandingsGroup"/>.</param>
/// <param name="Rows">In table order.</param>
public sealed record LiveStandingsGroup(string Name, IReadOnlyList<LiveStandingsRow> Rows);

/// <param name="Row">The note is that of the place the team is in now.</param>
/// <param name="Change">Places gained on the official table; negative if lost.</param>
/// <param name="IsLive">The team is playing now.</param>
public sealed record LiveStandingsRow(StandingsRow Row, int Change, bool IsLive);
