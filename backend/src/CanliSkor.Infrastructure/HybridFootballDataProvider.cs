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

    public async Task<MatchDetail?> GetMatchDetailAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default)
    {
        var detail = await espn.GetMatchDetailAsync(leagueCode, matchId, cancellationToken);
        if (detail?.Lineups is null)
        {
            return detail;
        }

        var enrichTask = transfermarkt.EnrichMatchLineupsWithMetaAsync(detail, cancellationToken);
        var coreStatsTask = espn.EnrichPlayerMatchStatsAsync(detail, cancellationToken);
        var homeCutoutsTask = portraits.GetTeamCutoutsAsync(detail.Match.HomeTeam.Name, detail.Match.LeagueCode, cancellationToken);
        var awayCutoutsTask = portraits.GetTeamCutoutsAsync(detail.Match.AwayTeam.Name, detail.Match.LeagueCode, cancellationToken);
        await Task.WhenAll(enrichTask, coreStatsTask, homeCutoutsTask, awayCutoutsTask);

        var (enrichedDetail, homeMeta, awayMeta) = await enrichTask;
        var withStats = MergeStats(enrichedDetail, await coreStatsTask);
        return await portraits.EnrichMatchDetailAsync(
            withStats,
            await homeCutoutsTask,
            await awayCutoutsTask,
            homeMeta,
            awayMeta,
            cancellationToken);
    }

    private static MatchDetail MergeStats(MatchDetail target, MatchDetail statsSource)
    {
        if (target.Lineups is null || statsSource.Lineups is null)
        {
            return target;
        }

        var statsById = new Dictionary<string, PlayerMatchStats>(StringComparer.Ordinal);
        foreach (var p in statsSource.Lineups.Home.Rows.SelectMany(r => r).Concat(statsSource.Lineups.Home.Bench)
            .Concat(statsSource.Lineups.Away.Rows.SelectMany(r => r)).Concat(statsSource.Lineups.Away.Bench))
        {
            statsById[p.Id] = p.Stats;
        }

        TeamLineup Apply(TeamLineup lineup)
        {
            LineupPlayer WithStats(LineupPlayer p) => statsById.TryGetValue(p.Id, out var s) ? p with { Stats = s } : p;
            return lineup with
            {
                Rows = lineup.Rows.Select(row => (IReadOnlyList<LineupPlayer>)row.Select(WithStats).ToList()).ToList(),
                Bench = lineup.Bench.Select(WithStats).ToList(),
            };
        }

        return target with
        {
            Lineups = new MatchLineups(Apply(target.Lineups.Home), Apply(target.Lineups.Away)),
        };
    }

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

    public async Task<TeamProfile?> GetTeamProfileAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default)
    {
        var profile = await espn.GetTeamProfileAsync(leagueCode, teamId, cancellationToken);
        if (profile is null)
        {
            return null;
        }

        var enriched = await transfermarkt.EnrichTeamAsync(profile, cancellationToken);
        return await portraits.EnrichTeamCoachAsync(enriched, cancellationToken);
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
