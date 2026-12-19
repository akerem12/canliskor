using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Espn;
using CanliSkor.Infrastructure.Transfermarkt;

namespace CanliSkor.Infrastructure;

/// <summary>
/// Combines ESPN (reliable real-time scoreboards, match stats, lineups, standings, fixtures) with
/// Transfermarkt enrichment (player portraits, head coach info, market values, preferred foot, contracts, injuries).
/// </summary>
internal sealed class HybridFootballDataProvider(
    EspnFootballDataProvider espn,
    TransfermarktEnrichmentService transfermarkt) : IFootballDataProvider
{
    public Task<LeagueScoreboard> GetScoreboardAsync(string leagueCode, DateOnly date, CancellationToken cancellationToken = default) =>
        espn.GetScoreboardAsync(leagueCode, date, cancellationToken);

    public async Task<MatchDetail?> GetMatchDetailAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default)
    {
        var detail = await espn.GetMatchDetailAsync(leagueCode, matchId, cancellationToken);
        return detail?.Lineups is null ? detail : await transfermarkt.EnrichMatchLineupsAsync(detail, cancellationToken);
    }

    public async Task<Squad?> GetSquadAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default)
    {
        var squad = await espn.GetSquadAsync(leagueCode, teamId, cancellationToken);
        return squad is null ? null : await transfermarkt.EnrichSquadAsync(squad, cancellationToken);
    }

    public Task<LeagueStandings?> GetStandingsAsync(string leagueCode, CancellationToken cancellationToken = default) =>
        espn.GetStandingsAsync(leagueCode, cancellationToken);

    public Task<LeagueTeams?> GetLeagueTeamsAsync(string leagueCode, CancellationToken cancellationToken = default) =>
        espn.GetLeagueTeamsAsync(leagueCode, cancellationToken);

    public Task<LeagueFixtures?> GetLeagueFixturesAsync(string leagueCode, DateOnly from, CancellationToken cancellationToken = default) =>
        espn.GetLeagueFixturesAsync(leagueCode, from, cancellationToken);

    public Task<LeagueFixtures?> GetLeagueSeasonAsync(string leagueCode, DateOnly today, CancellationToken cancellationToken = default) =>
        espn.GetLeagueSeasonAsync(leagueCode, today, cancellationToken);

    public async Task<TeamProfile?> GetTeamProfileAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default)
    {
        var profile = await espn.GetTeamProfileAsync(leagueCode, teamId, cancellationToken);
        return profile is null ? null : await transfermarkt.EnrichTeamAsync(profile, cancellationToken);
    }

    public async Task<PlayerProfile?> GetPlayerProfileAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default)
    {
        var profile = await espn.GetPlayerProfileAsync(leagueCode, playerId, cancellationToken);
        return profile is null ? null : await transfermarkt.EnrichPlayerAsync(leagueCode, profile, cancellationToken);
    }
}
