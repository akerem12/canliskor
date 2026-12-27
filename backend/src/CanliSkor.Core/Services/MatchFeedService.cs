using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Time;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Services;

/// <summary>
/// The matches of several teams and leagues as one list: the favourites page in one answer instead of one per team and
/// league. Works from what the team and league pages keep already, without the extras only a team's own page
/// shows, so opening one's favourites costs the sources as little as possible.
/// </summary>
public sealed class MatchFeedService(
    LeagueInfoService leagues,
    IMatchStore store,
    IOptionsMonitor<FootballOptions> footballOptions,
    TimeProvider timeProvider)
{
    /// <summary>What isn't there by then is reported as missing. Comfortably before the page itself stops waiting.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(12);

    public async Task<MatchFeed> GetAsync(
        IReadOnlyCollection<(string LeagueCode, string TeamId)> teams, IReadOnlyCollection<string> leagueCodes, CancellationToken cancellationToken = default)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(Patience);

        // Side by side; how many really reach the provider at once is the gate's business.
        var loadedTeams = Task.WhenAll(teams.Distinct().Select(async team =>
            (team.TeamId, Loaded: await OrNullAsync(ct => leagues.GetTeamScheduleAsync(team.LeagueCode, team.TeamId, ct), time.Token, cancellationToken))));
        var loadedLeagues = Task.WhenAll(leagueCodes.Distinct().Select(async code =>
            (Code: code, Loaded: await OrNullAsync(ct => leagues.GetSeasonAsync(code, ct), time.Token, cancellationToken))));
        await Task.WhenAll(loadedTeams, loadedLeagues);

        var schedules = (await loadedTeams).Where(team => team.Loaded is not null).Select(team => team.Loaded!.Value).ToList();
        var seasons = (await loadedLeagues).Where(league => league.Loaded is not null).Select(league => league.Loaded!.Value).ToList();

        // A favourite league's own name wins over the one a team's schedule gives it, and so does its copy of a match.
        var names = new Dictionary<string, League>(StringComparer.Ordinal);
        foreach (var competition in schedules.SelectMany(team => team.Competitions).Concat(seasons.Select(season => new League(season.LeagueCode, season.LeagueName))))
        {
            names[competition.Code] = competition;
        }

        var matches = new Dictionary<string, Match>(StringComparer.Ordinal);
        foreach (var match in schedules.SelectMany(team => team.RecentMatches)
            .Concat(schedules.SelectMany(team => team.UpcomingMatches))
            .Concat(seasons.SelectMany(season => season.Matches)))
        {
            matches[match.Id] = match;
        }

        await PutInLiveScoresAsync(matches, cancellationToken);

        return new MatchFeed(
            [.. matches.Values.OrderBy(match => match.KickoffUtc).ThenBy(match => match.Id, StringComparer.Ordinal)],
            [.. names.Values],
            [.. (await loadedTeams).Where(team => team.Loaded is null).Select(team => team.TeamId)],
            [.. (await loadedLeagues).Where(league => league.Loaded is null).Select(league => league.Code)]);
    }

    /// <summary>A team's schedule is a quarter of an hour old at times; the scoreboards have the score of right now.</summary>
    private async Task PutInLiveScoresAsync(Dictionary<string, Match> matches, CancellationToken cancellationToken)
    {
        var today = IstanbulTime.Today(timeProvider);
        foreach (var leagueCode in matches.Values.Select(match => match.LeagueCode).Distinct().Where(footballOptions.CurrentValue.Leagues.Contains).ToList())
        {
            foreach (var day in new[] { today.AddDays(-1), today })
            {
                foreach (var match in (await store.GetAsync(leagueCode, day, cancellationToken))?.Scoreboard.Matches ?? [])
                {
                    if (matches.ContainsKey(match.Id))
                    {
                        matches[match.Id] = match;
                    }
                }
            }
        }
    }

    /// <summary>One source that fails or takes too long costs only its own matches.</summary>
    private static async Task<T?> OrNullAsync<T>(Func<CancellationToken, Task<T?>> load, CancellationToken patience, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await load(patience);
        }
        catch (FootballDataProviderException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}

/// <param name="Matches">Played and to come, soonest first, each once.</param>
/// <param name="Competitions">The names of the competitions they belong to.</param>
/// <param name="MissingTeams">Ids of the teams whose matches couldn't be loaded.</param>
/// <param name="MissingLeagues">Codes of the leagues whose matches couldn't be loaded.</param>
public sealed record MatchFeed(
    IReadOnlyList<Match> Matches,
    IReadOnlyList<League> Competitions,
    IReadOnlyList<string> MissingTeams,
    IReadOnlyList<string> MissingLeagues);
