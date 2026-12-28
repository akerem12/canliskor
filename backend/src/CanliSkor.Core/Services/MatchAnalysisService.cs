using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <param name="Timeline">Null if it isn't known when anything happened.</param>
/// <param name="UpdatedUtc">When the match's detail was fetched from the data source.</param>
public sealed record MatchAnalysis(Match Match, MatchTimeline? Timeline, DateTimeOffset UpdatedUtc);

/// <summary>What the statistics page of a match shows beyond the match's own detail. Loaded only when somebody opens it.</summary>
public sealed class MatchAnalysisService(
    MatchDetailService details,
    LeagueInfoService leagues,
    MatchTimelines timelines,
    IExpectedGoalsSource expectedGoals)
{
    /// <summary>With fewer matches a team's numbers say nothing yet.</summary>
    public const int MinMatches = 3;

    private const int LastResults = 5;

    /// <returns>Null if the league isn't followed or the provider doesn't know the match.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<MatchAnalysis?> GetAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default)
    {
        if (await details.GetAsync(leagueCode, matchId, cancellationToken) is not { } snapshot)
        {
            return null;
        }

        var match = snapshot.Detail.Match;
        var timeline = timelines.Of(snapshot.Detail);
        if (timeline is { Source: TimelineSource.Commentary })
        {
            timeline = await expectedGoals.AddAsync(match, timeline, cancellationToken);
        }

        return new MatchAnalysis(match, timeline, snapshot.FetchedAtUtc);
    }

    /// <returns>
    /// Found is false if the league isn't followed or the provider doesn't know the match. The comparison is null if the
    /// competition has no table (friendlies) or either team has played too little.
    /// </returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<(bool Found, TeamComparison? Comparison)> CompareAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default)
    {
        if (await details.GetAsync(leagueCode, matchId, cancellationToken) is not { } snapshot)
        {
            return (false, null);
        }

        if (await leagues.GetStandingsAsync(leagueCode, cancellationToken) is not { Value.Groups.Count: > 0 } standings
            || await leagues.GetSeasonAsync(leagueCode, cancellationToken) is not { } season)
        {
            return (true, null);
        }

        return (true, Compare(snapshot.Detail.Match, season.Value.Matches, standings.Value));
    }

    /// <param name="season">The competition's matches this season, in kickoff order.</param>
    public static TeamComparison? Compare(Match match, IReadOnlyList<Match> season, LeagueStandings standings)
    {
        var before = season
            .Where(m => m.Status == MatchStatus.Finished && m.Score is not null && m.KickoffUtc < match.KickoffUtc && m.Id != match.Id)
            .ToList();
        var group = match.Status == MatchStatus.Scheduled
            ? standings.Groups.FirstOrDefault(g => new[] { match.HomeTeam.Id, match.AwayTeam.Id }.All(id => g.Rows.Any(row => row.Team.Id == id)))
            : null;

        TeamSeason? Of(string teamId, bool isHome)
        {
            var own = before.Where(m => m.HomeTeam.Id == teamId || m.AwayTeam.Id == teamId).ToList();
            if (own.Count < MinMatches)
            {
                return null;
            }

            var results = own.Select(m => TeamRecord.Of(teamId, m)).ToList();
            return new TeamSeason(
                group?.Rows.First(row => row.Team.Id == teamId).Rank,
                TeamRecord.Of(teamId, own),
                TeamRecord.Of(teamId, own.Where(m => (isHome ? m.HomeTeam : m.AwayTeam).Id == teamId)),
                CleanSheets: results.Count(r => r.GoalsAgainst == 0),
                Scoreless: results.Count(r => r.GoalsFor == 0),
                Last: [.. results.TakeLast(LastResults).Select(r => r.Result)]);
        }

        return Of(match.HomeTeam.Id, isHome: true) is { } home && Of(match.AwayTeam.Id, isHome: false) is { } away
            ? new TeamComparison(home, away)
            : null;
    }
}
