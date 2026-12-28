using CanliSkor.Core.Services;

namespace CanliSkor.Core.Domain;

/// <summary>Two teams about to meet, or as they were when they did: this season, in this competition, before this match.</summary>
public sealed record TeamComparison(TeamSeason Home, TeamSeason Away);

/// <param name="Rank">In the official table. Null if there is none, if they aren't in the same one, and once the match has started: the table moves on.</param>
/// <param name="AtVenue">At home for the home team, away for the away team.</param>
/// <param name="CleanSheets">Matches without conceding.</param>
/// <param name="Scoreless">Matches without scoring.</param>
/// <param name="Last">The latest five results, the newest last.</param>
public sealed record TeamSeason(
    int? Rank,
    TeamRecord All,
    TeamRecord AtVenue,
    int CleanSheets,
    int Scoreless,
    IReadOnlyList<MatchResult> Last);

public enum MatchResult
{
    Win,
    Draw,
    Loss,
}
