using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Espn;
using CanliSkor.Infrastructure.Portraits;
using CanliSkor.Infrastructure.Transfermarkt;

namespace CanliSkor.Infrastructure;

/// <summary>
/// Combines ESPN (reliable real-time scoreboards, match stats, lineups, standings, fixtures) with
/// Transfermarkt enrichment (coaches, market values, preferred foot, contracts, injuries, transfers)
/// and fresh transparent cutout portraits from TheSportsDB, EA Sports FC, and FotMob.
/// </summary>
internal sealed class HybridFootballDataProvider(
    EspnFootballDataProvider espn,
    TransfermarktEnrichmentService transfermarkt,
    PlayerPortraitService portraits) : IFootballDataProvider
{
    public Task<LeagueScoreboard> GetScoreboardAsync(string leagueCode, DateOnly date, CancellationToken cancellationToken = default) =>
        espn.GetScoreboardAsync(leagueCode, date, cancellationToken);

    /// <summary>
    /// ESPN alone: this is what live scores and notifications wait for, every few seconds. Photos, coaches and
    /// detailed statistics are added afterwards (<see cref="MatchDetailEnricher"/>).
    /// </summary>
    public Task<MatchDetail?> GetMatchDetailAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default) =>
        espn.GetMatchDetailAsync(leagueCode, matchId, cancellationToken);

    public async Task<Squad?> GetSquadAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default)
    {
        var squad = await espn.GetSquadAsync(leagueCode, teamId, cancellationToken);
        if (squad is null)
        {
            return null;
        }

        var enrichTask = transfermarkt.EnrichSquadWithMetaAsync(squad, cancellationToken);
        var cutoutsTask = portraits.GetTeamCutoutsAsync(squad.TeamName, squad.LeagueCode, cancellationToken);
        await Task.WhenAll(enrichTask, cutoutsTask);

        var (enrichedSquad, meta) = await enrichTask;
        return await portraits.EnrichSquadAsync(enrichedSquad, await cutoutsTask, meta, cancellationToken);
    }

    public Task<Squad?> GetRosterAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default) =>
        espn.GetSquadAsync(leagueCode, teamId, cancellationToken);

    public Task<PlayerProfile?> GetPlayerSummaryAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default) =>
        espn.GetPlayerSummaryAsync(leagueCode, playerId, cancellationToken);

    public Task<LeagueStandings?> GetStandingsAsync(string leagueCode, CancellationToken cancellationToken = default) =>
        espn.GetStandingsAsync(leagueCode, cancellationToken);

    public async Task<LeagueLeaders?> GetLeagueLeadersAsync(string leagueCode, CancellationToken cancellationToken = default)
    {
        var leaders = await espn.GetLeagueLeadersAsync(leagueCode, cancellationToken);
        return leaders is null || (leaders.Scorers.Count == 0 && leaders.Assisters.Count == 0)
            ? leaders
            : await portraits.EnrichLeagueLeadersAsync(leaders, cancellationToken);
    }

    public Task<LeagueTeams?> GetLeagueTeamsAsync(string leagueCode, CancellationToken cancellationToken = default) =>
        espn.GetLeagueTeamsAsync(leagueCode, cancellationToken);

    public Task<LeagueFixtures?> GetLeagueFixturesAsync(string leagueCode, DateOnly from, CancellationToken cancellationToken = default) =>
        espn.GetLeagueFixturesAsync(leagueCode, from, cancellationToken);

    public Task<LeagueFixtures?> GetLeagueSeasonAsync(string leagueCode, DateOnly today, CancellationToken cancellationToken = default) =>
        espn.GetLeagueSeasonAsync(leagueCode, today, cancellationToken);

    /// <summary>ESPN alone: a list of favourites asks for many teams at once and shows only their matches.</summary>
    public Task<TeamProfile?> GetTeamProfileAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default) =>
        espn.GetTeamProfileAsync(leagueCode, teamId, cancellationToken);

    public async Task<TeamExtras?> GetTeamExtrasAsync(TeamProfile team, CancellationToken cancellationToken = default)
    {
        var enriched = await portraits.EnrichTeamCoachAsync(await transfermarkt.EnrichTeamAsync(team, cancellationToken), cancellationToken);
        return new TeamExtras(enriched.Coach, enriched.MarketValue);
    }

    public async Task<PlayerProfile?> GetPlayerProfileAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default)
    {
        var profile = await espn.GetPlayerProfileAsync(leagueCode, playerId, cancellationToken);
        if (profile is null)
        {
            return null;
        }

        var (enriched, meta) = await transfermarkt.EnrichPlayerWithMetaAsync(leagueCode, profile, cancellationToken);
        var cutoutUrl = await portraits.GetPlayerCutoutAsync(
            profile.Name,
            meta?.CanonicalName,
            enriched.Team?.Name,
            leagueCode,
            meta?.JoinedClubDate,
            cancellationToken);
        return cutoutUrl is not null ? enriched with { PhotoUrl = cutoutUrl } : enriched;
    }
}
