using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Espn;
using CanliSkor.Infrastructure.Portraits;
using CanliSkor.Infrastructure.Transfermarkt;

namespace CanliSkor.Infrastructure;

/// <summary>Collects a match's extras from Transfermarkt, the portrait sites and ESPN's per-player statistics.</summary>
internal sealed class MatchExtrasLoader(
    EspnPlayerStatsClient playerStats,
    TransfermarktEnrichmentService transfermarkt,
    PlayerPortraitService portraits) : IMatchExtrasLoader
{
    public async Task<MatchExtras> LoadAsync(MatchDetail detail, CancellationToken cancellationToken)
    {
        var match = detail.Match;
        var statsTask = playerStats.GetAsync(detail, cancellationToken);
        var clubsTask = transfermarkt.EnrichMatchLineupsWithMetaAsync(detail, cancellationToken);
        var homeCutoutsTask = portraits.GetTeamCutoutsAsync(match.HomeTeam.Name, match.LeagueCode, cancellationToken);
        var awayCutoutsTask = portraits.GetTeamCutoutsAsync(match.AwayTeam.Name, match.LeagueCode, cancellationToken);
        await Task.WhenAll(statsTask, clubsTask, homeCutoutsTask, awayCutoutsTask);

        var (withClubs, homeMeta, awayMeta) = await clubsTask;
        var enriched = await portraits.EnrichMatchDetailAsync(
            withClubs, await homeCutoutsTask, await awayCutoutsTask, homeMeta, awayMeta, cancellationToken);

        var photos = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var player in enriched.Lineups is { } lineups ? Players(lineups.Home).Concat(Players(lineups.Away)) : [])
        {
            if (player.PhotoUrl is { } url)
            {
                photos[player.Id] = url;
            }
        }

        var stats = await statsTask;
        return new MatchExtras(
            photos,
            stats ?? new Dictionary<string, PlayerMatchStats>(),
            enriched.Lineups?.Home.Coach,
            enriched.Lineups?.Away.Coach,
            IsPostponed: stats is null);
    }

    private static IEnumerable<LineupPlayer> Players(TeamLineup lineup) => lineup.Rows.SelectMany(row => row).Concat(lineup.Bench);
}
