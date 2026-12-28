using System.Text.Json;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Http;
using Microsoft.Extensions.DependencyInjection;

namespace CanliSkor.Infrastructure.Espn;

/// <summary>
/// Detailed statistics of the players of one match, from ESPN's Core API: one request per player. It has an HTTP
/// client of its own, so failures here can't trip the circuit breaker that the live scores depend on.
/// </summary>
internal sealed class EspnPlayerStatsClient(
    IHttpClientFactory httpClientFactory,
    [FromKeyedServices(EspnPlayerStatsClient.HttpClientName)] RequestBudget budget)
{
    public const string HttpClientName = "EspnPlayerStats";

    private const int MaxConcurrentRequests = 8;

    /// <returns>
    /// By player id. Empty before kickoff; players whose request failed are left out. Null if this minute has no room left
    /// for all players of a match: then none is asked for, as half a team's numbers would be taken for all there are.
    /// </returns>
    public async Task<IReadOnlyDictionary<string, PlayerMatchStats>?> GetAsync(MatchDetail detail, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, PlayerMatchStats>(StringComparer.Ordinal);
        if (detail.Lineups is null || detail.Match.Status == MatchStatus.Scheduled)
        {
            return found;
        }

        var league = Uri.EscapeDataString(detail.Match.LeagueCode);
        var matchId = Uri.EscapeDataString(detail.Match.Id);
        var players = Played(detail.Lineups.Home, detail.Match.HomeTeam.Id).Concat(Played(detail.Lineups.Away, detail.Match.AwayTeam.Id)).ToList();
        if (!budget.TryTake(players.Count))
        {
            return null;
        }

        var client = httpClientFactory.CreateClient(HttpClientName);
        using var gate = new SemaphoreSlim(MaxConcurrentRequests);

        await Task.WhenAll(players.Select(async entry =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    $"leagues/{league}/events/{matchId}/competitions/{matchId}/competitors/{Uri.EscapeDataString(entry.TeamId)}/roster/{Uri.EscapeDataString(entry.Player.Id)}/statistics/0");
                request.Options.Set(RequestBudgetHandler.IsTaken, true);
                using var response = await client.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    return;
                }

                using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                var stats = EspnCorePlayerStatsMapper.Merge(entry.Player.Stats, json.RootElement);
                lock (found)
                {
                    found[entry.Player.Id] = stats;
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or JsonException or OperationCanceledException)
            {
                // Best effort: this player goes without.
            }
            finally
            {
                gate.Release();
            }
        }));

        return EspnCorePlayerStatsMapper.WithZeros(found);
    }

    private static IEnumerable<(string TeamId, LineupPlayer Player)> Played(TeamLineup lineup, string teamId) =>
        lineup.Rows.SelectMany(row => row).Concat(lineup.Bench.Where(p => p.CameOnAt is not null)).Select(p => (teamId, p));
}
