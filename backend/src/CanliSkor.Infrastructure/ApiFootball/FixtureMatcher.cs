using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.ApiFootball;

/// <summary>
/// Finds the API's number of one of our matches. League, season, both teams at home and away, and the time of the
/// kickoff all have to agree, and only one match may fit; otherwise there is none, and the match gets no ratings.
/// </summary>
internal sealed class FixtureMatcher
{
    /// <summary>
    /// How far the kickoffs may be apart: a match that starts late, no more. One moved to another day is only found
    /// once both sides know the new date.
    /// </summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromHours(3);

    /// <summary>Not played, or not to its end. Any other state will do: the list may be hours older than the match.</summary>
    private static readonly HashSet<string> CalledOff = new(StringComparer.Ordinal) { "PST", "CANC", "ABD", "AWD", "WO" };

    /// <summary>
    /// ESPN's team ids and the API's, seen in answers of both. A team that isn't here is told by its name the first
    /// time and has to keep its id from then on.
    /// </summary>
    private readonly Dictionary<string, int> _teams = new(StringComparer.Ordinal)
    {
        ["432"] = 645, // Galatasaray
        ["436"] = 611, // Fenerbahçe
        ["789"] = 994, // Göztepe
        ["997"] = 998, // Trabzonspor
        ["1895"] = 549, // Beşiktaş
        ["7656"] = 1007, // Rizespor
        ["9078"] = 996, // Alanyaspor
        ["11429"] = 3603, // Samsunspor
        ["20070"] = 3573, // Gaziantep
        ["20729"] = 3588, // Eyüpspor
        ["359"] = 42, // Arsenal
        ["384"] = 52, // Crystal Palace
    };

    /// <summary>Not thread-safe: it learns.</summary>
    /// <param name="fixtures">The matches of a day, as the API lists them.</param>
    public ApiFixture? Find(Match match, IReadOnlyList<ApiFixture> fixtures)
    {
        if (!ApiFootballOptions.LeagueIds.TryGetValue(match.LeagueCode, out var leagueId))
        {
            return null;
        }

        var fitting = fixtures.Where(fixture =>
            fixture.LeagueId == leagueId
            && fixture.Season == SeasonOf(match.KickoffUtc)
            && fixture.Status is { } status && !CalledOff.Contains(status)
            && IsSameTime(match, fixture)
            && IsSameTeam(match.HomeTeam, fixture.Home)
            && IsSameTeam(match.AwayTeam, fixture.Away)).Take(2).ToList();
        if (fitting is not [var found])
        {
            return null;
        }

        _teams[match.HomeTeam.Id] = found.Home.Id;
        _teams[match.AwayTeam.Id] = found.Away.Id;
        return found;
    }

    public static bool IsSameTime(Match match, ApiFixture fixture) => (match.KickoffUtc - fixture.KickoffUtc).Duration() <= Tolerance;

    /// <summary>The API names a season after the year it begins in. Both leagues begin in August and end in May.</summary>
    private static int SeasonOf(DateTimeOffset kickoff) => kickoff.Month >= 7 ? kickoff.Year : kickoff.Year - 1;

    private bool IsSameTeam(Team ours, ApiTeam theirs) =>
        _teams.TryGetValue(ours.Id, out var known)
            ? known == theirs.Id
            : !_teams.ContainsValue(theirs.Id) && NameWords.SameClub(ours.Name, theirs.Name);
}
