using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Tests.Services;

/// <summary>A made-up match for the ratings: eleven a side (h1 to h11, a1 to a11) and one substitute each, covered in detail.</summary>
internal static class RatedMatch
{
    public static readonly DateTimeOffset Kickoff = new(2026, 12, 27, 14, 0, 0, TimeSpan.Zero);

    /// <summary>An unremarkable match: passes at the usual rate for a midfielder and one goal conceded.</summary>
    public static readonly PlayerMatchStats Quiet = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1) { TotalPasses = 40, AccuratePasses = 34, TotalTackles = 0 };

    /// <summary>All there is for a league that isn't covered in detail.</summary>
    public static readonly PlayerMatchStats Outline = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1);

    public static LineupPlayer Player(string id = "p", PlayerPosition? position = PlayerPosition.Midfielder, PlayerMatchStats? stats = null, int? minutes = 90) =>
        new(id, id, id, null, position, null, null, stats ?? Quiet, MinutesPlayed: minutes);

    public static MatchLineups Lineups(PlayerMatchStats? stats = null, int minutes = 90) => new(Team("h", stats, minutes), Team("a", stats, minutes));

    public static MatchDetailSnapshot Snapshot(
        MatchStatus status = MatchStatus.Live, string clock = "60'", MatchLineups? lineups = null, TimeSpan? after = null, params MatchEvent[] events) =>
        new(
            new MatchDetail(
                new Match("1", "eng.1", Kickoff, status, clock, new Team("1", "Home", "Home", null), new Team("2", "Away", "Away", null), new Score(1, 1)),
                events, [], lineups ?? Lineups()),
            Kickoff + (after ?? TimeSpan.FromMinutes(75)));

    /// <summary>The line-ups with one player's numbers changed.</summary>
    public static MatchLineups With(this MatchLineups lineups, string id, Func<LineupPlayer, LineupPlayer> change)
    {
        TeamLineup Team(TeamLineup lineup) => lineup with
        {
            Rows = [.. lineup.Rows.Select(row => (IReadOnlyList<LineupPlayer>)[.. row.Select(p => p.Id == id ? change(p) : p)])],
            Bench = [.. lineup.Bench.Select(p => p.Id == id ? change(p) : p)],
        };

        return new MatchLineups(Team(lineups.Home), Team(lineups.Away));
    }

    private static TeamLineup Team(string side, PlayerMatchStats? stats, int minutes)
    {
        PlayerPosition Position(int number) => number switch
        {
            1 => PlayerPosition.Goalkeeper,
            <= 5 => PlayerPosition.Defender,
            <= 9 => PlayerPosition.Midfielder,
            _ => PlayerPosition.Forward,
        };

        return new TeamLineup(
            "4-4-2", null,
            [.. Enumerable.Range(1, 11).GroupBy(Position).Select(row => (IReadOnlyList<LineupPlayer>)[.. row.Select(n => Player($"{side}{n}", row.Key, stats, minutes))])],
            [Player($"{side}12", null, Outline, null)]);
    }
}
