using System.Net.Http.Json;
using System.Text.Json;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Transfermarkt;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PlayerClubMeta = CanliSkor.Infrastructure.Transfermarkt.TransfermarktEnrichmentService.PlayerClubMeta;

namespace CanliSkor.Infrastructure.Portraits;

/// <summary>
/// Fail-safe, aggressively cached transparent cutout portrait service combining EA Sports FC
/// (studio PNG portraits, pre-warmed non-blockingly), FotMob (live 2026/27 transparent cutouts
/// for recent transfers, stale-jersey replacements, and coaches), and TheSportsDB (single player
/// profiles only, avoiding 2 req/sec team-level 429 bans).
/// </summary>
internal sealed partial class PlayerPortraitService(
    IHttpClientFactory httpClientFactory,
    IMemoryCache cache,
    IOptionsMonitor<PortraitOptions> options,
    ILogger<PlayerPortraitService> logger)
{
    public const string EaClientName = "EaFcApi";
    public const string SportsDbClientName = "TheSportsDbApi";
    public const string FotMobSearchClientName = "FotMobSearchApi";

    private const string EaIndexCacheKey = "portraits:ea-team-index";
    private const int MaxConcurrentFotMobLookups = 16;
    private static readonly TimeSpan PerTeamEaTimeout = TimeSpan.FromSeconds(3);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly TimeSpan EaFiltersCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan TeamCutoutsCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan PlayerCutoutCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan FotMobCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(30);

    private readonly Lock _eaWarmupLock = new();
    private Task? _eaWarmupTask;

    /// <summary>Fetches and caches EA Sports FC's men's team index (single-flight safe).</summary>
    public Task WarmUpEaIndexAsync(CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || cache.TryGetValue(EaIndexCacheKey, out IReadOnlyList<EaTeamIndexEntry>? _))
        {
            return Task.CompletedTask;
        }

        lock (_eaWarmupLock)
        {
            if (_eaWarmupTask is { IsCompleted: false })
            {
                return _eaWarmupTask;
            }

            _eaWarmupTask = FetchAndCacheEaIndexAsync(cancellationToken);
            return _eaWarmupTask;
        }
    }

    private void EnsureEaIndexWarmupStarted()
    {
        if (!options.CurrentValue.Enabled)
        {
            return;
        }

        lock (_eaWarmupLock)
        {
            if (_eaWarmupTask is { IsCompleted: false })
            {
                return;
            }

            _eaWarmupTask = FetchAndCacheEaIndexAsync(CancellationToken.None);
        }
    }

    public async Task<IReadOnlyList<PortraitCandidate>> GetTeamCutoutsAsync(
        string teamName,
        string? leagueCode,
        CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || string.IsNullOrWhiteSpace(teamName))
        {
            return [];
        }

        var key = $"portraits:team:{TransfermarktMatcher.Normalize(teamName)}:{leagueCode ?? string.Empty}";
        if (cache.TryGetValue(key, out IReadOnlyList<PortraitCandidate>? cached) && cached is not null)
        {
            return cached;
        }

        // Never block a cold user request waiting for EA's 4-7s filters JSON; warm it in the background instead.
        if (!cache.TryGetValue(EaIndexCacheKey, out IReadOnlyList<EaTeamIndexEntry>? index) || index is null)
        {
            EnsureEaIndexWarmupStarted();
            return [];
        }

        try
        {
            var eaCutouts = await GetEaTeamCutoutsAsync(teamName, leagueCode, index, cancellationToken);
            cache.Set(key, eaCutouts, new MemoryCacheEntryOptions
            {
                Size = eaCutouts.Count > 0 ? 2 : 1,
                AbsoluteExpirationRelativeToNow = eaCutouts.Count > 0 ? TeamCutoutsCacheTtl : NegativeCacheTtl,
            });
            return eaCutouts;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogLookupFailed(ex, "team", teamName);
            return [];
        }
    }

    public async Task<string?> GetPlayerCutoutAsync(
        string playerName,
        string? canonicalName,
        string? teamName,
        string? leagueCode,
        DateOnly? joinedClubDate,
        CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || string.IsNullOrWhiteSpace(playerName))
        {
            return null;
        }

        var lookupKeyName = TransfermarktMatcher.Normalize(canonicalName ?? playerName);
        var key = $"portraits:player:{lookupKeyName}:{TransfermarktMatcher.Normalize(teamName)}:{joinedClubDate?.ToString("yyyyMMdd") ?? "none"}";
        if (cache.TryGetValue(key, out string? cached))
        {
            return cached;
        }

        try
        {
            PortraitCandidate? teamMatch = null;
            if (!string.IsNullOrWhiteSpace(teamName))
            {
                var teamCutouts = await GetTeamCutoutsAsync(teamName, leagueCode, cancellationToken);
                teamMatch = MatchFreshCutout(playerName, canonicalName, null, teamCutouts, joinedClubDate);
                if (teamMatch is { IsShouldersCutout: true })
                {
                    cache.Set(key, teamMatch.PhotoUrl, new MemoryCacheEntryOptions
                    {
                        Size = 1,
                        AbsoluteExpirationRelativeToNow = PlayerCutoutCacheTtl,
                    });
                    return teamMatch.PhotoUrl;
                }
            }

            // Use the canonical Unicode name when available so diacritics match on TheSportsDB search.
            var searchName = canonicalName ?? teamMatch?.Name ?? playerName;
            var tsdbClient = httpClientFactory.CreateClient(SportsDbClientName);
            var search = await GetOptionalAsync<TsdbPlayersResponse>(
                tsdbClient,
                $"searchplayers.php?p={Uri.EscapeDataString(searchName)}",
                cancellationToken);
            var shouldersUrl = search?.Player is { Count: > 0 } items
                ? PortraitMatcher.PickTsdbSearchCutout(searchName, teamName, items)
                : null;
            if (shouldersUrl is not null
                && !PortraitMatcher.IsCutoutFreshForClub(new PortraitCandidate(searchName, null, null, shouldersUrl, IsShouldersCutout: true), joinedClubDate))
            {
                shouldersUrl = null;
            }

            var resolved = shouldersUrl
                ?? teamMatch?.PhotoUrl
                ?? await GetFotMobCutoutAsync(playerName, canonicalName, teamName, isCoach: false, cancellationToken);

            cache.Set(key, resolved, new MemoryCacheEntryOptions
            {
                Size = 1,
                AbsoluteExpirationRelativeToNow = resolved is not null ? PlayerCutoutCacheTtl : NegativeCacheTtl,
            });
            return resolved;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogLookupFailed(ex, "player", playerName);
            return null;
        }
    }

    public async Task<MatchDetail> EnrichMatchDetailAsync(
        MatchDetail detail,
        IReadOnlyList<PortraitCandidate> homeCutouts,
        IReadOnlyList<PortraitCandidate> awayCutouts,
        IReadOnlyDictionary<string, PlayerClubMeta> homeMeta,
        IReadOnlyDictionary<string, PlayerClubMeta> awayMeta,
        CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || detail.Lineups is null)
        {
            return detail;
        }

        using var gate = new SemaphoreSlim(MaxConcurrentFotMobLookups);
        var homeTask = EnrichTeamLineupAsync(detail.Lineups.Home, detail.Match.HomeTeam.Name, homeCutouts, homeMeta, gate, cancellationToken);
        var awayTask = EnrichTeamLineupAsync(detail.Lineups.Away, detail.Match.AwayTeam.Name, awayCutouts, awayMeta, gate, cancellationToken);
        await Task.WhenAll(homeTask, awayTask);

        return detail with
        {
            Lineups = new MatchLineups(await homeTask, await awayTask),
        };
    }

    public async Task<Squad> EnrichSquadAsync(
        Squad squad,
        IReadOnlyList<PortraitCandidate> cutouts,
        IReadOnlyDictionary<string, PlayerClubMeta> meta,
        CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || squad.Players.Count == 0)
        {
            return squad;
        }

        using var gate = new SemaphoreSlim(MaxConcurrentFotMobLookups);
        var updated = new SquadPlayer[squad.Players.Count];
        var tasks = squad.Players.Select(async (player, index) =>
        {
            meta.TryGetValue(player.Id, out var clubMeta);
            var matched = MatchFreshCutout(player.Name, clubMeta?.CanonicalName, player.Jersey, cutouts, clubMeta?.JoinedClubDate);
            if (matched is not null)
            {
                updated[index] = player with { PhotoUrl = matched.PhotoUrl };
                return;
            }

            await gate.WaitAsync(cancellationToken);
            try
            {
                var fmUrl = await GetFotMobCutoutAsync(player.Name, clubMeta?.CanonicalName, squad.TeamName, isCoach: false, cancellationToken);
                updated[index] = fmUrl is not null ? player with { PhotoUrl = fmUrl } : player;
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);
        return squad with { Players = updated };
    }

    public async Task<TeamProfile> EnrichTeamCoachAsync(TeamProfile profile, CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || profile.Coach is null)
        {
            return profile;
        }

        var fmUrl = await GetFotMobCutoutAsync(profile.Coach.Name, profile.Coach.Name, profile.Team.Name, isCoach: true, cancellationToken);
        return fmUrl is not null
            ? profile with { Coach = profile.Coach with { PhotoUrl = fmUrl } }
            : profile;
    }

    /// <summary>
    /// Best-effort portrait enrichment for league scoring/assist leaders using EA team cutouts and FotMob fallback.
    /// Bounded by a tight timeout so cold leader loads remain responsive.
    /// </summary>
    public async Task<LeagueLeaders> EnrichLeagueLeadersAsync(LeagueLeaders leaders, CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || (leaders.Scorers.Count == 0 && leaders.Assisters.Count == 0))
        {
            return leaders;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(3.5));

        var allPlayers = leaders.Scorers.Concat(leaders.Assisters).DistinctBy(p => p.PlayerId, StringComparer.Ordinal).ToList();
        var distinctTeams = allPlayers.Select(p => p.Team).DistinctBy(t => t.Id, StringComparer.Ordinal).ToList();

        var cutoutsByTeam = new Dictionary<string, IReadOnlyList<PortraitCandidate>>(StringComparer.Ordinal);
        await Task.WhenAll(distinctTeams.Select(async team =>
        {
            try
            {
                var teamCutouts = await GetTeamCutoutsAsync(team.Name, leaders.LeagueCode, timeoutCts.Token);
                lock (cutoutsByTeam)
                {
                    cutoutsByTeam[team.Id] = teamCutouts;
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is OperationCanceledException or HttpRequestException)
            {
                // Skip this team's cutouts and let FotMob fallback or initials handle it.
            }
        }));

        var resolvedPhotos = new Dictionary<string, string>(StringComparer.Ordinal);
        using var gate = new SemaphoreSlim(MaxConcurrentFotMobLookups);

        await Task.WhenAll(allPlayers.Select(async player =>
        {
            IReadOnlyList<PortraitCandidate> teamCutouts;
            lock (cutoutsByTeam)
            {
                teamCutouts = cutoutsByTeam.GetValueOrDefault(player.Team.Id) ?? [];
            }

            var matched = MatchFreshCutout(player.PlayerName, null, null, teamCutouts, null);
            if (matched is not null)
            {
                lock (resolvedPhotos)
                {
                    resolvedPhotos[player.PlayerId] = matched.PhotoUrl;
                }

                return;
            }

            try
            {
                await gate.WaitAsync(timeoutCts.Token);
                try
                {
                    var fmUrl = await GetFotMobCutoutAsync(player.PlayerName, null, player.Team.Name, isCoach: false, timeoutCts.Token);
                    if (fmUrl is not null)
                    {
                        lock (resolvedPhotos)
                        {
                            resolvedPhotos[player.PlayerId] = fmUrl;
                        }
                    }
                }
                finally
                {
                    gate.Release();
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is OperationCanceledException or HttpRequestException)
            {
                // Best-effort portrait lookup timed out or failed.
            }
        }));

        if (resolvedPhotos.Count == 0)
        {
            return leaders;
        }

        LeagueLeader Apply(LeagueLeader leader) =>
            resolvedPhotos.TryGetValue(leader.PlayerId, out var url) ? leader with { PhotoUrl = url } : leader;

        return leaders with
        {
            Scorers = [.. leaders.Scorers.Select(Apply)],
            Assisters = [.. leaders.Assisters.Select(Apply)],
        };
    }

    public static MatchDetail ApplyToMatchDetail(
        MatchDetail detail,
        IReadOnlyList<PortraitCandidate> homeCutouts,
        IReadOnlyList<PortraitCandidate> awayCutouts)
    {
        if (detail.Lineups is null || (homeCutouts.Count == 0 && awayCutouts.Count == 0))
        {
            return detail;
        }

        return detail with
        {
            Lineups = new MatchLineups(
                ApplyToLineup(detail.Lineups.Home, homeCutouts),
                ApplyToLineup(detail.Lineups.Away, awayCutouts)),
        };
    }

    public static Squad ApplyToSquad(Squad squad, IReadOnlyList<PortraitCandidate> cutouts)
    {
        if (cutouts.Count == 0 || squad.Players.Count == 0)
        {
            return squad;
        }

        var updated = squad.Players.Select(player =>
        {
            var matched = PortraitMatcher.MatchPlayerCutout(player.Name, player.Jersey, cutouts);
            return matched is not null ? player with { PhotoUrl = matched.PhotoUrl } : player;
        }).ToList();

        return squad with { Players = updated };
    }

    private async Task<TeamLineup> EnrichTeamLineupAsync(
        TeamLineup lineup,
        string teamName,
        IReadOnlyList<PortraitCandidate> cutouts,
        IReadOnlyDictionary<string, PlayerClubMeta> meta,
        SemaphoreSlim gate,
        CancellationToken cancellationToken)
    {
        var allPlayers = lineup.Rows.SelectMany(r => r).Concat(lineup.Bench).ToList();
        var resolvedPhotos = new Dictionary<string, string>(StringComparer.Ordinal);

        var playerTasks = allPlayers.Select(async player =>
        {
            meta.TryGetValue(player.Id, out var clubMeta);
            var matched = MatchFreshCutout(player.Name, clubMeta?.CanonicalName, player.Jersey, cutouts, clubMeta?.JoinedClubDate);
            if (matched is not null)
            {
                lock (resolvedPhotos)
                {
                    resolvedPhotos[player.Id] = matched.PhotoUrl;
                }
                return;
            }

            await gate.WaitAsync(cancellationToken);
            try
            {
                var fmUrl = await GetFotMobCutoutAsync(player.Name, clubMeta?.CanonicalName, teamName, isCoach: false, cancellationToken);
                if (fmUrl is not null)
                {
                    lock (resolvedPhotos)
                    {
                        resolvedPhotos[player.Id] = fmUrl;
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        });

        Task<string?> coachTask = Task.FromResult<string?>(null);
        if (lineup.Coach is { } coachInfo)
        {
            coachTask = ResolveCoachWithGateAsync(coachInfo.Name, teamName, gate, cancellationToken);
        }

        await Task.WhenAll(playerTasks.Append(coachTask));
        var coachPhoto = await coachTask;

        LineupPlayer WithPhoto(LineupPlayer player) =>
            resolvedPhotos.TryGetValue(player.Id, out var url) ? player with { PhotoUrl = url } : player;

        return lineup with
        {
            Coach = lineup.Coach is not null && coachPhoto is not null
                ? lineup.Coach with { PhotoUrl = coachPhoto }
                : lineup.Coach,
            Rows = lineup.Rows.Select(row => (IReadOnlyList<LineupPlayer>)row.Select(WithPhoto).ToList()).ToList(),
            Bench = lineup.Bench.Select(WithPhoto).ToList(),
        };
    }

    private async Task<string?> ResolveCoachWithGateAsync(
        string coachName,
        string teamName,
        SemaphoreSlim gate,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await GetFotMobCutoutAsync(coachName, coachName, teamName, isCoach: true, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private static PortraitCandidate? MatchFreshCutout(
        string espnName,
        string? canonicalName,
        string? jersey,
        IReadOnlyList<PortraitCandidate> cutouts,
        DateOnly? joinedClubDate)
    {
        if (cutouts.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(canonicalName))
        {
            var fromCanonical = PortraitMatcher.MatchPlayerCutout(canonicalName, jersey, cutouts, joinedClubDate);
            if (fromCanonical is not null)
            {
                return fromCanonical;
            }
        }

        return PortraitMatcher.MatchPlayerCutout(espnName, jersey, cutouts, joinedClubDate);
    }

    private static TeamLineup ApplyToLineup(TeamLineup lineup, IReadOnlyList<PortraitCandidate> cutouts)
    {
        if (cutouts.Count == 0)
        {
            return lineup;
        }

        LineupPlayer WithCutout(LineupPlayer player)
        {
            var matched = PortraitMatcher.MatchPlayerCutout(player.Name, player.Jersey, cutouts);
            return matched is not null ? player with { PhotoUrl = matched.PhotoUrl } : player;
        }

        return lineup with
        {
            Rows = lineup.Rows.Select(row => (IReadOnlyList<LineupPlayer>)row.Select(WithCutout).ToList()).ToList(),
            Bench = lineup.Bench.Select(WithCutout).ToList(),
        };
    }

    private async Task<string?> GetFotMobCutoutAsync(
        string espnName,
        string? canonicalName,
        string? teamName,
        bool isCoach,
        CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled)
        {
            return null;
        }

        var primaryName = string.IsNullOrWhiteSpace(canonicalName) ? espnName : canonicalName;
        var key = $"portraits:fm:{TransfermarktMatcher.Normalize(primaryName)}:{TransfermarktMatcher.Normalize(teamName)}:{(isCoach ? 1 : 0)}";
        if (cache.TryGetValue(key, out string? cached))
        {
            return cached;
        }

        try
        {
            var searchClient = httpClientFactory.CreateClient(FotMobSearchClientName);
            var firstResponse = await GetOptionalAsync<FotMobSuggestResponse>(
                searchClient,
                $"searchapi/suggest?term={Uri.EscapeDataString(primaryName)}&lang=en",
                cancellationToken);
            var matchedId = PortraitMatcher.PickFotMobId(primaryName, teamName, isCoach, firstResponse)
                ?? (!string.Equals(primaryName, espnName, StringComparison.OrdinalIgnoreCase)
                    ? PortraitMatcher.PickFotMobId(espnName, teamName, isCoach, firstResponse)
                    : null);

            // Only issue a single fallback query when the first suggest call returned zero candidates.
            if (matchedId is null && !HasAnyOptions(firstResponse))
            {
                var fallbackTerm = PickFallbackSearchTerm(espnName, primaryName);
                if (fallbackTerm is not null)
                {
                    var secondResponse = await GetOptionalAsync<FotMobSuggestResponse>(
                        searchClient,
                        $"searchapi/suggest?term={Uri.EscapeDataString(fallbackTerm)}&lang=en",
                        cancellationToken);
                    matchedId = PortraitMatcher.PickFotMobId(primaryName, teamName, isCoach, secondResponse)
                        ?? (!string.Equals(primaryName, espnName, StringComparison.OrdinalIgnoreCase)
                            ? PortraitMatcher.PickFotMobId(espnName, teamName, isCoach, secondResponse)
                            : null);
                }
            }

            string? resolved = null;
            if (matchedId is not null)
            {
                var relativePath = $"image_resources/playerimages/{Uri.EscapeDataString(matchedId)}.png";
                resolved = new Uri(new Uri(options.CurrentValue.FotMobImageBaseUrl), relativePath).ToString();
            }

            cache.Set(key, resolved, new MemoryCacheEntryOptions
            {
                Size = 1,
                AbsoluteExpirationRelativeToNow = resolved is not null ? FotMobCacheTtl : NegativeCacheTtl,
            });
            return resolved;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogLookupFailed(ex, isCoach ? "fotmob-coach" : "fotmob-player", primaryName);
            return null;
        }
    }

    private static bool HasAnyOptions(FotMobSuggestResponse? response) =>
        response?.SquadMemberSuggest?.Any(group => group.Options is { Count: > 0 }) == true;

    private static string? PickFallbackSearchTerm(string espnName, string primaryName)
    {
        if (!string.Equals(TransfermarktMatcher.Normalize(espnName), TransfermarktMatcher.Normalize(primaryName), StringComparison.Ordinal))
        {
            return espnName.Trim();
        }

        var parts = primaryName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && parts[^1].Length >= 4 ? parts[^1] : null;
    }

    private async Task<IReadOnlyList<PortraitCandidate>> GetEaTeamCutoutsAsync(
        string teamName,
        string? leagueCode,
        IReadOnlyList<EaTeamIndexEntry> index,
        CancellationToken cancellationToken)
    {
        var eaTeamId = PortraitMatcher.MatchEaTeamId(teamName, leagueCode, index);
        if (eaTeamId is null)
        {
            return [];
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(PerTeamEaTimeout);

        var client = httpClientFactory.CreateClient(EaClientName);
        var response = await GetOptionalAsync<EaPlayersResponse>(
            client,
            $"ea-sports-fc?locale=en&limit=60&team={eaTeamId.Value}",
            timeoutCts.Token);
        if (response?.Items is not { Count: > 0 } items)
        {
            return [];
        }

        var results = new List<PortraitCandidate>(items.Count);
        foreach (var item in items)
        {
            var url = PortraitMatcher.ValidCutoutUrl(item.AvatarUrl);
            if (url is null)
            {
                continue;
            }

            var fullName = string.Join(' ', new[] { item.FirstName?.Trim(), item.LastName?.Trim() }.Where(s => !string.IsNullOrEmpty(s)));
            if (fullName.Length == 0 && !string.IsNullOrWhiteSpace(item.CommonName))
            {
                fullName = item.CommonName.Trim();
            }

            if (fullName.Length == 0)
            {
                continue;
            }

            results.Add(new PortraitCandidate(
                fullName,
                string.IsNullOrWhiteSpace(item.CommonName) ? null : item.CommonName.Trim(),
                null,
                url,
                IsShouldersCutout: false));
        }

        return results;
    }

    private async Task FetchAndCacheEaIndexAsync(CancellationToken cancellationToken)
    {
        try
        {
            var client = httpClientFactory.CreateClient(EaClientName);
            var filters = await GetOptionalAsync<EaFiltersResponse>(client, "ea-sports-fc/filters?locale=en", cancellationToken);
            var index = new List<EaTeamIndexEntry>();

            foreach (var group in filters?.TeamGroups ?? [])
            {
                if (group.Gender?.Id != 0 || group.Teams is null)
                {
                    continue;
                }

                foreach (var team in group.Teams)
                {
                    if (!string.IsNullOrWhiteSpace(team.Label))
                    {
                        index.Add(new EaTeamIndexEntry(team.Id, team.Label.Trim(), group.Id));
                    }
                }
            }

            cache.Set(EaIndexCacheKey, (IReadOnlyList<EaTeamIndexEntry>)index, new MemoryCacheEntryOptions
            {
                Size = index.Count > 0 ? 2 : 1,
                AbsoluteExpirationRelativeToNow = index.Count > 0 ? EaFiltersCacheTtl : NegativeCacheTtl,
            });
            LogEaIndexWarmed(index.Count);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogLookupFailed(ex, "ea-filters-warmup", EaIndexCacheKey);
        }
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Pre-warmed EA Sports FC portrait team index ({Count} clubs)")]
    private partial void LogEaIndexWarmed(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Portrait cutout lookup skipped for {Kind} '{Name}'")]
    private partial void LogLookupFailed(Exception exception, string kind, string name);
}
