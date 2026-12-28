using System.Collections.Concurrent;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Time;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Services;

/// <summary>
/// League tables, team profiles and player profiles, loaded on request and cached in the store. Same rules as the other
/// request-driven loads: followed leagues only, a few provider calls at a time across the app
/// (<see cref="OnDemandFetchGate"/>), and the last good copy is served if the provider fails.
/// </summary>
public sealed partial class LeagueInfoService(
    IFootballDataProvider provider,
    IMatchStore store,
    OnDemandFetchGate gate,
    ProviderMisses misses,
    IOptionsMonitor<FootballOptions> footballOptions,
    TimeProvider timeProvider,
    ILogger<LeagueInfoService> logger)
{
    /// <summary>A table only moves when a match ends (or a goal is scored); a few minutes behind is fine.</summary>
    public static readonly TimeSpan StandingsRefreshAfter = TimeSpan.FromMinutes(5);

    /// <summary>Results and fixtures of one team change a couple of times a week.</summary>
    public static readonly TimeSpan TeamRefreshAfter = TimeSpan.FromMinutes(15);

    /// <summary>Fixture lists change rarely: a postponement, a kickoff time moved for television.</summary>
    public static readonly TimeSpan FixturesRefreshAfter = TimeSpan.FromMinutes(30);

    /// <summary>A match that kicked off this long ago still counts as coming up, so one in play doesn't vanish from the list.</summary>
    public static readonly TimeSpan UpcomingGrace = TimeSpan.FromHours(3);

    /// <summary>A player's season totals move when they play: a couple of times a week.</summary>
    public static readonly TimeSpan PlayerRefreshAfter = TimeSpan.FromMinutes(30);

    /// <summary>League scoring and assist leaders move after matches; refreshing twice an hour is fresh enough.</summary>
    public static readonly TimeSpan LeadersRefreshAfter = TimeSpan.FromMinutes(30);

    /// <summary>Who plays in a league changes once a season.</summary>
    public static readonly TimeSpan TeamsRefreshAfter = TimeSpan.FromHours(24);

    /// <summary>Who is in a squad, or at which club a player is, changes with a transfer: the next day is soon enough.</summary>
    public static readonly TimeSpan RosterRefreshAfter = TimeSpan.FromHours(24);

    /// <summary>Followed leagues in display order, with the names the provider gave on today's scoreboards.</summary>
    public async Task<IReadOnlyList<League>> GetLeaguesAsync(CancellationToken cancellationToken = default)
    {
        var today = IstanbulTime.Today(timeProvider);
        var leagues = new List<League>();
        foreach (var code in footballOptions.CurrentValue.Leagues)
        {
            // Right after a start the poller may not have reached a league yet: its code stands in for the name.
            var snapshot = await store.GetAsync(code, today, cancellationToken);
            leagues.Add(snapshot?.Scoreboard.League ?? new League(code, code));
        }

        return leagues;
    }

    /// <summary>
    /// Teams of the followed leagues whose name contains <paramref name="query"/>. The first search loads every
    /// league's team list (one provider call each, kept for a day); after that searching costs nothing.
    /// A league whose list can't be loaded is left out rather than failing the search.
    /// </summary>
    public async Task<IReadOnlyList<TeamSearchResult>> SearchTeamsAsync(string? query, CancellationToken cancellationToken = default)
    {
        if (TeamSearch.Normalize(query).Length < TeamSearch.MinQueryLength)
        {
            return [];
        }

        // Side by side: whoever searches first waits for the slowest list, not for all of them one after another.
        var leagues = await Task.WhenAll((await GetLeaguesAsync(cancellationToken)).Select(async league =>
            (league, Teams: await GetTeamsOrNullAsync(league.Code, cancellationToken))));
        return TeamSearch.Find(query, [.. leagues.Where(l => l.Teams is not null).Select(l => (l.league, l.Teams!))]);
    }

    /// <returns>Null if the league isn't followed or the provider doesn't know it.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public Task<Timestamped<LeagueTeams>?> GetTeamsAsync(string leagueCode, CancellationToken cancellationToken = default) =>
        GetAsync($"teams:{leagueCode}", leagueCode, TeamsRefreshAfter, ct => provider.GetLeagueTeamsAsync(leagueCode, ct), cancellationToken);

    private async Task<IReadOnlyList<Team>?> GetTeamsOrNullAsync(string leagueCode, CancellationToken cancellationToken)
    {
        try
        {
            return (await GetTeamsAsync(leagueCode, cancellationToken))?.Value.Teams;
        }
        catch (FootballDataProviderException ex)
        {
            LogLoadFailed(ex, $"teams:{leagueCode}");
            return null;
        }
    }

    /// <summary>
    /// Names and crests of teams known by their ids, from the same lists the search uses. Whatever can't be found
    /// within <paramref name="patience"/> is left out: a name is never worth waiting long for.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, Team>> FindTeamsAsync(
        IReadOnlyCollection<(string LeagueCode, string TeamId)> wanted, TimeSpan patience, CancellationToken cancellationToken = default)
    {
        var found = new Dictionary<string, Team>(StringComparer.Ordinal);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(patience);
        foreach (var league in wanted.GroupBy(team => team.LeagueCode))
        {
            try
            {
                foreach (var team in await GetTeamsOrNullAsync(league.Key, time.Token) ?? [])
                {
                    if (league.Any(w => w.TeamId == team.Id))
                    {
                        found[team.Id] = team;
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }

        return found;
    }

    /// <returns>Null if the league isn't followed or the provider doesn't know it.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public Task<Timestamped<LeagueStandings>?> GetStandingsAsync(string leagueCode, CancellationToken cancellationToken = default) =>
        GetAsync($"standings:{leagueCode}", leagueCode, StandingsRefreshAfter, ct => provider.GetStandingsAsync(leagueCode, ct), cancellationToken);

    /// <returns>Null if the league isn't followed or the provider doesn't know it.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public Task<Timestamped<LeagueLeaders>?> GetLeadersAsync(string leagueCode, CancellationToken cancellationToken = default) =>
        GetAsync($"leaders:{leagueCode}", leagueCode, LeadersRefreshAfter, ct => provider.GetLeagueLeadersAsync(leagueCode, ct), cancellationToken);

    /// <summary>The league's matches still to be played, this month and next, soonest first.</summary>
    /// <returns>Null if the league isn't followed or the provider doesn't know it.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<Timestamped<LeagueFixtures>?> GetFixturesAsync(string leagueCode, CancellationToken cancellationToken = default)
    {
        var today = IstanbulTime.Today(timeProvider);
        var entry = await GetAsync(
            // The month is part of the key: on the 1st a new pair of months is loaded.
            $"fixtures:{leagueCode}:{today.Year}-{today.Month}",
            leagueCode,
            FixturesRefreshAfter,
            ct => provider.GetLeagueFixturesAsync(leagueCode, today, ct),
            cancellationToken);
        if (entry is null)
        {
            return null;
        }

        // The cached list is the whole two months; what has been played since is dropped on the way out.
        var earliest = timeProvider.GetUtcNow() - UpcomingGrace;
        var upcoming = entry.Value.Matches
            .Where(m => m.KickoffUtc >= earliest && m.Status is MatchStatus.Scheduled or MatchStatus.Live or MatchStatus.HalfTime)
            .OrderBy(m => m.KickoffUtc)
            .ToList();

        return entry with { Value = entry.Value with { Matches = upcoming } };
    }

    /// <summary>
    /// The league's whole season, played and to come, in kickoff order. The list itself is reloaded now and then;
    /// yesterday's and today's matches are taken from the live scoreboards, so a match in play shows its score.
    /// </summary>
    /// <returns>Null if the league isn't followed or the provider doesn't know it.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<Timestamped<LeagueFixtures>?> GetSeasonAsync(string leagueCode, CancellationToken cancellationToken = default)
    {
        var today = IstanbulTime.Today(timeProvider);
        var entry = await GetAsync(
            $"season:{leagueCode}",
            leagueCode,
            FixturesRefreshAfter,
            ct => provider.GetLeagueSeasonAsync(leagueCode, today, ct),
            cancellationToken);
        if (entry is null)
        {
            return null;
        }

        var live = new Dictionary<string, Match>();
        foreach (var day in new[] { today.AddDays(-1), today })
        {
            foreach (var match in (await store.GetAsync(leagueCode, day, cancellationToken))?.Scoreboard.Matches ?? [])
            {
                live[match.Id] = match;
            }
        }

        return live.Count == 0
            ? entry
            : entry with { Value = entry.Value with { Matches = [.. entry.Value.Matches.Select(m => live.GetValueOrDefault(m.Id) ?? m)] } };
    }

    /// <summary>
    /// The table with today's results in it as they stand. Only looks further, and asks for the season's results, while a
    /// match of the league is in play or has lately ended.
    /// </summary>
    /// <returns>Null if there is nothing to add to the official table: that one is all there is.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<Timestamped<LiveStandings>?> GetLiveStandingsAsync(string leagueCode, CancellationToken cancellationToken = default)
    {
        var today = IstanbulTime.Today(timeProvider);
        var now = timeProvider.GetUtcNow();
        ScoreboardSnapshot? newest = null;
        foreach (var day in new[] { today.AddDays(-1), today })
        {
            if (await store.GetAsync(leagueCode, day, cancellationToken) is { } snapshot && snapshot.Scoreboard.Matches.Any(match => LiveTable.IsOpen(match, now)))
            {
                newest = snapshot;
            }
        }

        if (newest is null
            || await GetStandingsAsync(leagueCode, cancellationToken) is not { Value.Groups.Count: > 0 } standings
            || await GetSeasonAsync(leagueCode, cancellationToken) is not { } season)
        {
            return null;
        }

        return LiveTable.Calculate(standings.Value, season.Value.Matches, now) is { } live
            ? new Timestamped<LiveStandings>(live, newest.FetchedAtUtc)
            : null;
    }

    /// <summary>How the teams of the league's tables have been doing at home, away and lately. Worked out from what is there anyway.</summary>
    /// <returns>Null if the league isn't followed or the provider doesn't know it. Without groups if there is no table or no result yet.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<Timestamped<LeagueForm>?> GetFormAsync(string leagueCode, CancellationToken cancellationToken = default) =>
        await GetStandingsAsync(leagueCode, cancellationToken) is { } standings && await GetSeasonAsync(leagueCode, cancellationToken) is { } season
            ? new Timestamped<LeagueForm>(TeamForms.Of(standings.Value, season.Value.Matches, timeProvider.GetUtcNow()), season.FetchedAtUtc)
            : null;

    /// <summary>A team's page: its schedule, and what the other sources know of it.</summary>
    /// <returns>Null if the league isn't followed or the provider doesn't know the team in it.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public async Task<Timestamped<TeamProfile>?> GetTeamAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default)
    {
        var team = await GetTeamScheduleAsync(leagueCode, teamId, cancellationToken);
        if (team is null)
        {
            return null;
        }

        var extras = await GetAsync(
            $"team-extras:{leagueCode}:{teamId}", leagueCode, TeamRefreshAfter, ct => provider.GetTeamExtrasAsync(team.Value, ct), cancellationToken);
        return extras is null
            ? team
            : team with { Value = team.Value with { Coach = extras.Value.Coach, MarketValue = extras.Value.MarketValue } };
    }

    /// <summary>A team with its matches but without the extras of <see cref="GetTeamAsync"/>, for where only the matches are shown.</summary>
    /// <returns>Null if the league isn't followed or the provider doesn't know the team in it.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public Task<Timestamped<TeamProfile>?> GetTeamScheduleAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default) =>
        GetAsync($"team:{leagueCode}:{teamId}", leagueCode, TeamRefreshAfter, ct => provider.GetTeamProfileAsync(leagueCode, teamId, ct), cancellationToken);

    /// <param name="leagueCode">The league the player was found in. A player is the same in every league; it only has to be a followed one.</param>
    /// <returns>Null if the league isn't followed or the provider doesn't know the player.</returns>
    /// <exception cref="FootballDataProviderException">Loading failed and nothing is cached.</exception>
    public Task<Timestamped<PlayerProfile>?> GetPlayerAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default) =>
        GetAsync($"player:{playerId}", leagueCode, PlayerRefreshAfter, ct => provider.GetPlayerProfileAsync(leagueCode, playerId, ct), cancellationToken);

    /// <summary>Who may play for a team, by id. Best effort: null if it can't be told.</summary>
    public async Task<IReadOnlyList<string>?> GetRosterAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default)
    {
        var key = $"roster:{leagueCode}:{teamId}";
        try
        {
            var roster = await GetAsync(key, leagueCode, RosterRefreshAfter, ct => provider.GetRosterAsync(leagueCode, teamId, ct), cancellationToken);
            return roster?.Value.Players.Select(player => player.Id).ToList();
        }
        catch (FootballDataProviderException ex)
        {
            LogLoadFailed(ex, key);
            return null;
        }
    }

    /// <summary>
    /// Who these players are and where they play now, one request each, and a day later at the earliest again while they are asked for. Whoever can't be found within
    /// <paramref name="patience"/> is left out; what was asked for meanwhile is there the next time.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, PlayerProfile>> FindPlayersAsync(
        IReadOnlyCollection<(string LeagueCode, string PlayerId)> wanted, TimeSpan patience, CancellationToken cancellationToken = default)
    {
        var found = new ConcurrentDictionary<string, PlayerProfile>(StringComparer.Ordinal);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(patience);
        await Task.WhenAll(wanted.DistinctBy(player => player.PlayerId).Select(async player =>
        {
            var key = PlayerSummaryKey(player.PlayerId);
            try
            {
                if (await GetAsync(
                    key, player.LeagueCode, RosterRefreshAfter,
                    ct => provider.GetPlayerSummaryAsync(player.LeagueCode, player.PlayerId, ct), time.Token) is { } summary)
                {
                    found[player.PlayerId] = summary.Value;
                }
            }
            catch (FootballDataProviderException ex)
            {
                LogLoadFailed(ex, key);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Out of time.
            }
        }));
        return found;
    }

    /// <summary>The same from memory alone: whoever hasn't been looked up lately is left out.</summary>
    public async Task<IReadOnlyDictionary<string, PlayerProfile>> KnownPlayersAsync(IEnumerable<string> playerIds, CancellationToken cancellationToken = default)
    {
        var known = new Dictionary<string, PlayerProfile>(StringComparer.Ordinal);
        foreach (var playerId in playerIds)
        {
            if (await store.GetCachedAsync<PlayerProfile>(PlayerSummaryKey(playerId), cancellationToken) is { } summary)
            {
                known[playerId] = summary.Value;
            }
        }

        return known;
    }

    private static string PlayerSummaryKey(string playerId) => $"player-summary:{playerId}";

    /// <summary>From the cache, or loaded: once for everybody who asks at the same time.</summary>
    /// <param name="load">Must not get anything else from here: only a few loads run at a time, and one would wait for the other.</param>
    internal async Task<Timestamped<T>?> GetAsync<T>(
        string key, string leagueCode, TimeSpan refreshAfter, Func<CancellationToken, Task<T?>> load, CancellationToken cancellationToken)
        where T : class
    {
        // Only followed leagues: requests can't make us fetch anything else from the provider.
        if (!footballOptions.CurrentValue.Leagues.Contains(leagueCode))
        {
            return null;
        }

        var cached = await store.GetCachedAsync<T>(key, cancellationToken);
        if (cached is not null && IsFresh(cached, refreshAfter))
        {
            return cached;
        }

        return await misses.LoadOrCopyAsync(key, cached, ct => LoadAsync(key, refreshAfter, load, ct), cancellationToken);
    }

    private bool IsFresh<T>(Timestamped<T> entry, TimeSpan refreshAfter)
        where T : class => timeProvider.GetUtcNow() - entry.FetchedAtUtc < refreshAfter;

    private async Task<Timestamped<T>?> LoadAsync<T>(
        string key, TimeSpan refreshAfter, Func<CancellationToken, Task<T?>> load, CancellationToken cancellationToken)
        where T : class
    {
        using (await gate.AcquireKeyAsync($"cached:{key}", cancellationToken))
        {
            // Another request for this resource may have loaded it while we waited.
            var cached = await store.GetCachedAsync<T>(key, cancellationToken);
            if (cached is not null && IsFresh(cached, refreshAfter))
            {
                return cached;
            }

            if (misses.IsUnknown(key))
            {
                return null;
            }

            if (misses.FailedLately(key))
            {
                return cached ?? throw new FootballDataProviderException($"Loading {key} failed a moment ago.");
            }

            using (await gate.AcquireAsync(cancellationToken))
            {
                try
                {
                    var value = await load(cancellationToken);
                    if (value is null)
                    {
                        misses.Unknown(key);
                        return null;
                    }

                    var entry = new Timestamped<T>(value, timeProvider.GetUtcNow());
                    await store.SetCachedAsync(key, entry, cancellationToken);
                    return entry;
                }
                catch (FootballDataProviderException ex)
                {
                    misses.Failed(key, ex);
                    if (cached is null)
                    {
                        throw;
                    }

                    LogLoadFailed(ex, key);
                    return cached;
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Loading {Key} failed; going on with what is cached, if anything")]
    private partial void LogLoadFailed(Exception exception, string key);
}
