using System.Net.Http.Json;
using System.Text.Json;
using CanliSkor.Core.Domain;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CanliSkor.Infrastructure.Transfermarkt;

/// <summary>
/// Fail-safe, aggressively cached metadata enrichment backed by Transfermarkt's quickselect and internal JSON APIs.
/// Any failure or missing match logs a warning and returns the unmodified ESPN domain model.
/// </summary>
internal sealed partial class TransfermarktEnrichmentService(
    IHttpClientFactory httpClientFactory,
    IMemoryCache cache,
    IOptionsMonitor<TransfermarktOptions> options,
    ILogger<TransfermarktEnrichmentService> logger)
{
    public const string ApiClientName = "TransfermarktApi";
    public const string WebClientName = "TransfermarktWeb";

    private const int BatchSize = 40;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly TimeSpan CompetitionCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan ClubMetaCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan SquadPlayersCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan PlayerEnrichCacheTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(30);

    private sealed record CachedClubMeta(CoachInfo? Coach, string? MarketValue);
    private sealed record CachedPlayerEnrichment(
        string? PhotoUrl,
        string? PreferredFoot,
        string? MarketValue,
        string? ContractUntil,
        IReadOnlyList<PlayerInjury>? Injuries);

    public async Task<TeamProfile> EnrichTeamAsync(TeamProfile profile, CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || profile.IsNationalTeam)
        {
            return profile;
        }

        try
        {
            var clubId = await ResolveClubIdAsync(
                profile.Team.Name,
                CandidateLeagueCodes(profile.LeagueCode, profile.Competitions.Select(c => c.Code)),
                cancellationToken);
            if (clubId is null)
            {
                return profile;
            }

            var meta = await GetClubMetaAsync(clubId, cancellationToken);
            return meta is null
                ? profile
                : profile with { Coach = meta.Coach, MarketValue = meta.MarketValue };
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogEnrichmentFailed(ex, "team", profile.Team.Name);
            return profile;
        }
    }

    public async Task<Squad> EnrichSquadAsync(Squad squad, CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || squad.Players.Count == 0)
        {
            return squad;
        }

        try
        {
            var clubId = await ResolveClubIdAsync(squad.TeamName, [squad.LeagueCode], cancellationToken);
            if (clubId is null)
            {
                return squad;
            }

            var tmPlayers = await GetClubPlayersAsync(clubId, cancellationToken);
            if (tmPlayers.Count == 0)
            {
                return squad;
            }

            var matches = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var player in squad.Players)
            {
                var tmId = TransfermarktMatcher.MatchPlayerId(player.Name, player.Jersey, tmPlayers);
                if (tmId is not null)
                {
                    matches[player.Id] = tmId;
                }
            }

            if (matches.Count == 0)
            {
                return squad;
            }

            var details = await GetBatchPlayerDetailsAsync(clubId, matches.Values.Distinct().ToList(), cancellationToken);
            var enriched = squad.Players.Select(player =>
            {
                if (matches.TryGetValue(player.Id, out var tmId) && details.TryGetValue(tmId, out var data))
                {
                    return player with
                    {
                        PhotoUrl = TransfermarktMatcher.ValidPortraitUrl(data.PortraitUrl),
                        MarketValue = TransfermarktMatcher.FormatMoney(data.MarketValueDetails?.Current?.Compact),
                    };
                }
                return player;
            }).ToList();

            return squad with { Players = enriched };
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogEnrichmentFailed(ex, "squad", squad.TeamName);
            return squad;
        }
    }

    public async Task<PlayerProfile> EnrichPlayerAsync(string leagueCode, PlayerProfile profile, CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || profile.Team is null)
        {
            return profile;
        }

        try
        {
            var leagues = CandidateLeagueCodes(leagueCode, profile.Competitions.Select(c => c.LeagueCode));
            var clubId = await ResolveClubIdAsync(profile.Team.Name, leagues, cancellationToken);
            if (clubId is null)
            {
                return profile;
            }

            var tmPlayers = await GetClubPlayersAsync(clubId, cancellationToken);
            var tmPlayerId = TransfermarktMatcher.MatchPlayerId(profile.Name, profile.Jersey, tmPlayers);
            if (tmPlayerId is null)
            {
                return profile;
            }

            var enrichment = await GetPlayerEnrichmentAsync(tmPlayerId, cancellationToken);
            if (enrichment is null)
            {
                return profile;
            }

            return profile with
            {
                PhotoUrl = enrichment.PhotoUrl,
                PreferredFoot = enrichment.PreferredFoot,
                MarketValue = enrichment.MarketValue,
                ContractUntil = enrichment.ContractUntil,
                Injuries = enrichment.Injuries,
            };
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogEnrichmentFailed(ex, "player", profile.Name);
            return profile;
        }
    }

    private static IEnumerable<string> CandidateLeagueCodes(string primary, IEnumerable<string?> others)
    {
        yield return primary;
        foreach (var code in others)
        {
            if (!string.IsNullOrWhiteSpace(code) && !string.Equals(code, primary, StringComparison.OrdinalIgnoreCase))
            {
                yield return code;
            }
        }
    }

    private async Task<string?> ResolveClubIdAsync(string espnTeamName, IEnumerable<string> espnLeagueCodes, CancellationToken cancellationToken)
    {
        var checkedComps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var leagueCode in espnLeagueCodes)
        {
            var tmComp = TransfermarktMatcher.ToCompetitionCode(leagueCode);
            if (tmComp is null || !checkedComps.Add(tmComp))
            {
                continue;
            }

            var teams = await GetCompetitionTeamsAsync(tmComp, cancellationToken);
            var matched = TransfermarktMatcher.MatchClubId(espnTeamName, teams);
            if (matched is not null)
            {
                return matched;
            }
        }

        return null;
    }

    private async Task<IReadOnlyList<TmQuickTeam>> GetCompetitionTeamsAsync(string tmCompCode, CancellationToken cancellationToken)
    {
        var key = $"tm:comp:{tmCompCode}";
        if (cache.TryGetValue(key, out IReadOnlyList<TmQuickTeam>? cached) && cached is not null)
        {
            return cached;
        }

        var client = httpClientFactory.CreateClient(WebClientName);
        var teams = await client.GetFromJsonAsync<List<TmQuickTeam>>($"quickselect/teams/{Uri.EscapeDataString(tmCompCode)}", JsonOptions, cancellationToken) ?? [];
        cache.Set(key, (IReadOnlyList<TmQuickTeam>)teams, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = teams.Count > 0 ? CompetitionCacheTtl : NegativeCacheTtl,
        });
        return teams;
    }

    private async Task<IReadOnlyList<TmQuickPlayer>> GetClubPlayersAsync(string clubId, CancellationToken cancellationToken)
    {
        var key = $"tm:club-players:{clubId}";
        if (cache.TryGetValue(key, out IReadOnlyList<TmQuickPlayer>? cached) && cached is not null)
        {
            return cached;
        }

        var client = httpClientFactory.CreateClient(WebClientName);
        var players = await client.GetFromJsonAsync<List<TmQuickPlayer>>($"quickselect/players/{Uri.EscapeDataString(clubId)}", JsonOptions, cancellationToken) ?? [];
        cache.Set(key, (IReadOnlyList<TmQuickPlayer>)players, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = players.Count > 0 ? SquadPlayersCacheTtl : NegativeCacheTtl,
        });
        return players;
    }

    private async Task<CachedClubMeta?> GetClubMetaAsync(string clubId, CancellationToken cancellationToken)
    {
        var key = $"tm:club-meta:{clubId}";
        if (cache.TryGetValue(key, out CachedClubMeta? cached))
        {
            return cached;
        }

        var client = httpClientFactory.CreateClient(ApiClientName);
        var clubTask = client.GetFromJsonAsync<TmEnvelope<TmClubData>>($"club/{Uri.EscapeDataString(clubId)}", JsonOptions, cancellationToken);
        var coachLinkTask = client.GetFromJsonAsync<TmEnvelope<TmClubCoachData>>($"club/{Uri.EscapeDataString(clubId)}/coach", JsonOptions, cancellationToken);
        await Task.WhenAll(clubTask, coachLinkTask);

        var marketValue = TransfermarktMatcher.FormatMoney((await clubTask)?.Data?.SquadDetails?.CurrentMarketValue?.Compact);
        var coachLink = (await coachLinkTask)?.Data;

        CoachInfo? coach = null;
        if (!string.IsNullOrWhiteSpace(coachLink?.CoachId))
        {
            var coachData = (await client.GetFromJsonAsync<TmEnvelope<TmCoachData>>(
                $"coach/{Uri.EscapeDataString(coachLink.CoachId)}", JsonOptions, cancellationToken))?.Data;
            if (!string.IsNullOrWhiteSpace(coachData?.Name))
            {
                var since = coachLink.StartDate is { Length: >= 10 } ? coachLink.StartDate[..10] : null;
                coach = new CoachInfo(
                    coachData.Name.Trim(),
                    coachData.LifeDates?.Age,
                    TransfermarktMatcher.ValidPortraitUrl(coachData.PortraitUrl),
                    since,
                    string.IsNullOrWhiteSpace(coachData.Attributes?.License?.Name) ? null : coachData.Attributes.License.Name.Trim());
            }
        }

        var result = new CachedClubMeta(coach, marketValue);
        cache.Set(key, result, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = coach is not null || marketValue is not null ? ClubMetaCacheTtl : NegativeCacheTtl,
        });
        return result;
    }

    private async Task<Dictionary<string, TmPlayerData>> GetBatchPlayerDetailsAsync(string clubId, IReadOnlyList<string> tmIds, CancellationToken cancellationToken)
    {
        var key = $"tm:squad-batch:{clubId}";
        if (cache.TryGetValue(key, out Dictionary<string, TmPlayerData>? cached) && cached is not null)
        {
            return cached;
        }

        var client = httpClientFactory.CreateClient(ApiClientName);
        var map = new Dictionary<string, TmPlayerData>(StringComparer.Ordinal);

        for (var i = 0; i < tmIds.Count; i += BatchSize)
        {
            var chunk = tmIds.Skip(i).Take(BatchSize);
            var query = string.Join('&', chunk.Select(id => $"ids[]={Uri.EscapeDataString(id)}"));
            var response = await client.GetFromJsonAsync<TmEnvelope<List<TmPlayerData>>>($"players?{query}", JsonOptions, cancellationToken);
            foreach (var item in response?.Data ?? [])
            {
                if (!string.IsNullOrEmpty(item.Id))
                {
                    map[item.Id] = item;
                }
            }
        }

        cache.Set(key, map, new MemoryCacheEntryOptions
        {
            Size = 2,
            AbsoluteExpirationRelativeToNow = map.Count > 0 ? SquadPlayersCacheTtl : NegativeCacheTtl,
        });
        return map;
    }

    private async Task<CachedPlayerEnrichment?> GetPlayerEnrichmentAsync(string tmPlayerId, CancellationToken cancellationToken)
    {
        var key = $"tm:player:{tmPlayerId}";
        if (cache.TryGetValue(key, out CachedPlayerEnrichment? cached))
        {
            return cached;
        }

        var client = httpClientFactory.CreateClient(ApiClientName);
        var escaped = Uri.EscapeDataString(tmPlayerId);
        var profileTask = GetOptionalAsync<TmEnvelope<TmPlayerData>>(client, $"player/{escaped}", cancellationToken);
        var injuryTask = GetOptionalAsync<TmEnvelope<TmInjuriesData>>(client, $"player/{escaped}/injury", cancellationToken);
        var absenceTask = GetOptionalAsync<TmEnvelope<TmAbsencesData>>(client, $"player/{escaped}/absence", cancellationToken);
        await Task.WhenAll(profileTask, injuryTask, absenceTask);

        var playerData = (await profileTask)?.Data;
        var injuriesData = (await injuryTask)?.Data?.Injuries;
        var absencesData = (await absenceTask)?.Data?.Absences;

        var mergedInjuries = TransfermarktMatcher.MergeInjuries(injuriesData, absencesData);
        var result = new CachedPlayerEnrichment(
            TransfermarktMatcher.ValidPortraitUrl(playerData?.PortraitUrl),
            string.IsNullOrWhiteSpace(playerData?.Attributes?.PreferredFoot?.Name) ? null : playerData.Attributes.PreferredFoot.Name.Trim(),
            TransfermarktMatcher.FormatMoney(playerData?.MarketValueDetails?.Current?.Compact),
            string.IsNullOrWhiteSpace(playerData?.Attributes?.ContractUntil) ? null : playerData.Attributes.ContractUntil.Trim(),
            mergedInjuries);

        cache.Set(key, result, new MemoryCacheEntryOptions
        {
            Size = 1,
            AbsoluteExpirationRelativeToNow = playerData is not null ? PlayerEnrichCacheTtl : NegativeCacheTtl,
        });
        return result;
    }

    private static async Task<T?> GetOptionalAsync<T>(HttpClient client, string url, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Transfermarkt enrichment skipped for {Kind} '{Name}'")]
    private partial void LogEnrichmentFailed(Exception exception, string kind, string name);
}
