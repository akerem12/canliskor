using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Services;

/// <summary>
/// How players have been doing: their season and latest matches with the minutes they took, and who leads a competition.
/// Everything comes from the data source again when it is needed, so nothing has to be stored for good.
/// </summary>
public sealed class PlayerStatsService(LeagueInfoService leagues, IPlayerNumbersSource source)
{
    /// <summary>The longer of the two stretches of matches that are added up.</summary>
    public const int LastMatches = 10;

    private const int LatestMatches = 5;

    /// <summary>These lists cost more requests than others and change little in a day.</summary>
    public static readonly TimeSpan BoardsRefreshAfter = TimeSpan.FromHours(3);

    /// <returns>Null if the league isn't followed or the source doesn't know the player in it.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<Timestamped<PlayerForm>?> GetFormAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default)
    {
        // Tells which matches there were and when. Loaded before and not within, as only a few loads run at a time.
        if (await leagues.GetSeasonAsync(leagueCode, cancellationToken) is not { } season)
        {
            return null;
        }

        return await leagues.GetAsync(
            $"player-form:{leagueCode}:{playerId}",
            leagueCode,
            LeagueInfoService.PlayerRefreshAfter,
            ct => LoadFormAsync(leagueCode, playerId, season.Value.Matches, ct),
            cancellationToken);
    }

    /// <returns>Null if the league isn't followed or the source doesn't know it.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<Timestamped<LeaderBoards>?> GetBoardsAsync(string leagueCode, BoardGroup group, CancellationToken cancellationToken = default)
    {
        if (await leagues.GetTeamsAsync(leagueCode, cancellationToken) is not { } teams)
        {
            return null;
        }

        return await leagues.GetAsync(
            $"boards:{leagueCode}:{group}",
            leagueCode,
            BoardsRefreshAfter,
            ct => source.GetBoardsAsync(leagueCode, group, teams.Value.Teams, ct),
            cancellationToken);
    }

    private async Task<PlayerForm?> LoadFormAsync(string leagueCode, string playerId, IReadOnlyList<Match> season, CancellationToken cancellationToken)
    {
        if (await source.GetSeasonAsync(leagueCode, playerId, cancellationToken) is not { } numbers)
        {
            return null;
        }

        var teamOf = TeamsOf(numbers.Matches, season);
        var candidates = season
            .Where(match => match.Status == MatchStatus.Finished && teamOf.ContainsKey(match.Id))
            .OrderByDescending(match => match.KickoffUtc)
            .ToList();

        var latest = new List<PlayedMatch>();
        // Now and then somebody is listed who stayed on the bench: then one more match is looked at.
        for (var done = 0; latest.Count < LastMatches && done < candidates.Count;)
        {
            var next = candidates.Skip(done).Take(LastMatches - latest.Count).ToList();
            var found = await Task.WhenAll(next.Select(async match =>
                await source.GetMatchAsync(match, teamOf[match.Id], playerId, cancellationToken) is { } played ? new PlayedMatch(match, teamOf[match.Id], played) : null));
            latest.AddRange(found.OfType<PlayedMatch>());
            done += next.Count;
        }

        return new PlayerForm(
            leagueCode,
            playerId,
            // Without a match in the present season the numbers are an earlier one's.
            latest.Count == 0 ? PlayerNumbers.None : numbers.Total,
            PlayerNumbers.Sum([.. latest.Select(played => played.Numbers)]),
            PlayerNumbers.Sum([.. latest.Take(LatestMatches).Select(played => played.Numbers)]),
            latest);
    }

    /// <summary>Whom the player played for in each match. Where it is given for both sides, that is the team of the nearest match that isn't.</summary>
    private static Dictionary<string, string> TeamsOf(IReadOnlyList<(string MatchId, string TeamId)> played, IReadOnlyList<Match> season)
    {
        var kickoffs = season.DistinctBy(match => match.Id).ToDictionary(match => match.Id, match => match.KickoffUtc);
        var matches = played.Where(entry => kickoffs.ContainsKey(entry.MatchId)).GroupBy(entry => entry.MatchId, entry => entry.TeamId)
            .Select(match => (Id: match.Key, Kickoff: kickoffs[match.Key], Teams: match.Distinct().ToList()))
            .ToList();
        var certain = matches.Where(match => match.Teams.Count == 1).ToList();
        return matches.ToDictionary(match => match.Id, match => match.Teams.Count == 1
            ? match.Teams[0]
            : certain.Where(other => match.Teams.Contains(other.Teams[0])).OrderBy(other => (other.Kickoff - match.Kickoff).Duration()).Select(other => other.Teams[0]).FirstOrDefault()
                ?? match.Teams[0]);
    }
}
