using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Time;
using CanliSkor.Infrastructure.Espn.Dtos;
using Polly;

namespace CanliSkor.Infrastructure.Espn;

/// <summary>
/// The only class that talks to ESPN. The injected HttpClient is a typed client from IHttpClientFactory,
/// with base address and resilience (retry, timeout, circuit breaker) configured in DependencyInjection.
/// </summary>
internal sealed class EspnFootballDataProvider(
    HttpClient httpClient, EspnDayCache days, EspnPlayerHistoryCache histories, TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // Standings live in another branch of ESPN's API than everything under the base address ("/apis/site/v2/...").
    private const string StandingsPath = "/apis/v2/sports/soccer/";

    // So do players' pages.
    private const string AthletesPath = "/apis/common/v3/sports/soccer/";

    private const string AllCompetitions = "all";

    /// <summary>More than any league plays in a month; ESPN's default would cut a busy month short.</summary>
    private const int MonthLimit = 300;

    /// <summary>More than any competition plays in a calendar year (Brazil's Serie A: about 380).</summary>
    private const int YearLimit = 1000;

    /// <summary>More than any competition has teams (international friendlies: about 200).</summary>
    private const int TeamsLimit = 500;

    /// <summary>A player's earlier seasons are an extra: the page doesn't wait longer than this for them.</summary>
    private static readonly TimeSpan HistoryPatience = TimeSpan.FromSeconds(6);

    /// <summary>So one player's page doesn't take the whole budget of the moment.</summary>
    private const int MaxParallelSeasons = 4;

    /// <summary>
    /// ESPN files matches under their US Eastern date, so a 02:00 Istanbul kickoff (e.g. an evening game in Brazil)
    /// is listed under the previous day. An Istanbul day always lies within the previous and the same Eastern day,
    /// so we fetch both and keep the matches whose kickoff falls on the requested Istanbul date.
    /// </summary>
    public async Task<LeagueScoreboard> GetScoreboardAsync(string leagueCode, DateOnly date, CancellationToken cancellationToken = default)
    {
        // Both at once, so a day being browsed (or a goal being polled) arrives in half the time.
        var both = await Task.WhenAll(GetEspnDayAsync(date.AddDays(-1)), GetEspnDayAsync(date));
        var (previousDay, sameDay) = (both[0], both[1]);

        var matches = previousDay.Matches.Concat(sameDay.Matches)
            .Where(m => IstanbulTime.DateOf(m.KickoffUtc) == date)
            .DistinctBy(m => m.Id)
            .OrderBy(m => m.KickoffUtc)
            .ToList();

        return sameDay with { Date = date, Matches = matches };

        Task<LeagueScoreboard> GetEspnDayAsync(DateOnly espnDate) =>
            days.GetAsync(leagueCode, espnDate, () => FetchEspnDayAsync(leagueCode, espnDate), cancellationToken);
    }

    public async Task<MatchDetail?> GetMatchDetailAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default)
    {
        var url = Fresh($"{Uri.EscapeDataString(leagueCode)}/summary?event={Uri.EscapeDataString(matchId)}");
        var response = await GetOrNullAsync<EspnSummaryResponse>(url, $"summary for match '{matchId}' in '{leagueCode}'", cancellationToken);

        // An unknown match is a 404. An answer about no match at all is a failure: what is known of the match stays.
        if (response is { Header: null })
        {
            throw new FootballDataProviderException($"ESPN returned a summary without the match for '{matchId}' in '{leagueCode}'.");
        }

        return response is null || EspnSummaryMapper.Map(response, leagueCode) is not { } detail ? null : EspnCorrections.Apply(detail);
    }

    public async Task<Squad?> GetSquadAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default)
    {
        // ESPN only serves a team under a league it plays in.
        var url = $"{Uri.EscapeDataString(leagueCode)}/teams/{Uri.EscapeDataString(teamId)}/roster";
        var response = await GetOrNullAsync<EspnRosterResponse>(url, $"roster for team '{teamId}' in '{leagueCode}'", cancellationToken);

        return response is null || EspnRosterMapper.Map(response, leagueCode) is not { } squad ? null : EspnCorrections.Apply(squad);
    }

    public async Task<LeagueStandings?> GetStandingsAsync(string leagueCode, CancellationToken cancellationToken = default)
    {
        var url = StandingsPath + $"{Uri.EscapeDataString(leagueCode)}/standings";
        var response = await GetOrNullAsync<EspnStandingsResponse>(url, $"standings for '{leagueCode}'", cancellationToken);

        return response is null ? null : EspnTeamMapper.MapStandings(response, leagueCode);
    }

    public async Task<LeagueLeaders?> GetLeagueLeadersAsync(string leagueCode, CancellationToken cancellationToken = default)
    {
        var leagueUrl = $"https://sports.core.api.espn.com/v2/sports/soccer/leagues/{Uri.EscapeDataString(leagueCode)}";
        string leagueName;
        string? leadersUrl;

        try
        {
            using var leagueResponse = await httpClient.GetAsync(leagueUrl, cancellationToken);
            if (leagueResponse.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                return null;
            }

            leagueResponse.EnsureSuccessStatusCode();
            using var leagueDoc = await JsonDocument.ParseAsync(await leagueResponse.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            (leagueName, leadersUrl) = EspnLeadersMapper.ParseLeagueRoot(leagueDoc.RootElement, leagueCode);
        }
        catch (Exception ex) when (IsProviderFailure(ex, cancellationToken))
        {
            throw new FootballDataProviderException($"Failed to fetch ESPN league metadata for '{leagueCode}'.", ex);
        }

        if (leadersUrl is null)
        {
            return new LeagueLeaders(leagueCode, leagueName, [], []);
        }

        IReadOnlyList<EspnLeadersMapper.RawLeaderStub> rawScorers;
        IReadOnlyList<EspnLeadersMapper.RawLeaderStub> rawAssisters;
        try
        {
            using var leadersResponse = await httpClient.GetAsync(leadersUrl, cancellationToken);
            if (leadersResponse.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                // Cups and friendlies often have no season leaderboards.
                return new LeagueLeaders(leagueCode, leagueName, [], []);
            }

            leadersResponse.EnsureSuccessStatusCode();
            using var leadersDoc = await JsonDocument.ParseAsync(await leadersResponse.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            (rawScorers, rawAssisters) = EspnLeadersMapper.ExtractRawLeaders(leadersDoc.RootElement);
        }
        catch (Exception ex) when (IsProviderFailure(ex, cancellationToken))
        {
            throw new FootballDataProviderException($"Failed to fetch ESPN leaders for '{leagueCode}'.", ex);
        }

        if (rawScorers.Count == 0 && rawAssisters.Count == 0)
        {
            return new LeagueLeaders(leagueCode, leagueName, [], []);
        }

        var allStubs = rawScorers.Concat(rawAssisters).ToList();
        var teamsTask = FetchTeamsBestEffortAsync(leagueCode, cancellationToken);
        var athletesTask = FetchAthletesBestEffortAsync(allStubs, cancellationToken);
        await Task.WhenAll(teamsTask, athletesTask);

        var teams = await teamsTask;
        var athletes = await athletesTask;

        var missingTeams = allStubs
            .Where(s => s.TeamId is not null && s.TeamUrl is not null && !teams.ContainsKey(s.TeamId))
            .DistinctBy(s => s.TeamId!, StringComparer.Ordinal)
            .ToList();

        if (missingTeams.Count > 0)
        {
            using var teamGate = new SemaphoreSlim(8);
            await Task.WhenAll(missingTeams.Select(async stub =>
            {
                try
                {
                    await teamGate.WaitAsync(cancellationToken);
                    try
                    {
                        using var resp = await httpClient.GetAsync(stub.TeamUrl!, cancellationToken);
                        if (!resp.IsSuccessStatusCode) return;
                        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                        if (EspnLeadersMapper.ParseTeam(doc.RootElement, stub.TeamId!) is { } team)
                        {
                            lock (teams)
                            {
                                teams[team.Id] = team;
                            }
                        }
                    }
                    finally
                    {
                        teamGate.Release();
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or JsonException or TaskCanceledException or ExecutionRejectedException)
                {
                    // Leave this team unresolved; its leader row is skipped.
                }
            }));
        }

        var leaders = EspnLeadersMapper.BuildLeaders(leagueCode, leagueName, rawScorers, rawAssisters, athletes, teams);
        return EspnCorrections.Apply(leaders);
    }

    private async Task<Dictionary<string, Team>> FetchTeamsBestEffortAsync(string leagueCode, CancellationToken cancellationToken)
    {
        try
        {
            var leagueTeams = await GetLeagueTeamsAsync(leagueCode, cancellationToken);
            return leagueTeams?.Teams.ToDictionary(t => t.Id, StringComparer.Ordinal) ?? [];
        }
        catch (FootballDataProviderException)
        {
            return [];
        }
    }

    private async Task<Dictionary<string, (string Name, PlayerPosition? Position)>> FetchAthletesBestEffortAsync(
        IReadOnlyList<EspnLeadersMapper.RawLeaderStub> stubs,
        CancellationToken cancellationToken)
    {
        var distinct = stubs.DistinctBy(s => s.PlayerId, StringComparer.Ordinal).ToList();
        var athletes = new Dictionary<string, (string Name, PlayerPosition? Position)>(StringComparer.Ordinal);
        using var gate = new SemaphoreSlim(16);

        await Task.WhenAll(distinct.Select(async stub =>
        {
            try
            {
                await gate.WaitAsync(cancellationToken);
                try
                {
                    using var resp = await httpClient.GetAsync(stub.AthleteUrl, cancellationToken);
                    if (!resp.IsSuccessStatusCode) return;
                    using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                    if (EspnLeadersMapper.ParseAthlete(doc.RootElement) is { } parsed)
                    {
                        lock (athletes)
                        {
                            athletes[stub.PlayerId] = parsed;
                        }
                    }
                }
                finally
                {
                    gate.Release();
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or JsonException or TaskCanceledException or ExecutionRejectedException)
            {
                // Skip this player so the rest of the leaderboard still loads.
            }
        }));

        return athletes;
    }

    public async Task<LeagueTeams?> GetLeagueTeamsAsync(string leagueCode, CancellationToken cancellationToken = default)
    {
        var url = $"{Uri.EscapeDataString(leagueCode)}/teams?limit={TeamsLimit}";
        var response = await GetOrNullAsync<EspnTeamsResponse>(url, $"teams of '{leagueCode}'", cancellationToken);
        if (response is null)
        {
            return null;
        }

        var teams = (response.Sports?.FirstOrDefault()?.Leagues?.FirstOrDefault()?.Teams ?? [])
            .Where(t => !string.IsNullOrEmpty(t.Team?.Id) && !string.IsNullOrEmpty(t.Team.DisplayName))
            .Select(t => EspnScoreboardMapper.MapTeam(t.Team!))
            .ToList();

        return new LeagueTeams(leagueCode, teams);
    }

    public async Task<LeagueFixtures?> GetLeagueFixturesAsync(string leagueCode, DateOnly from, CancellationToken cancellationToken = default)
    {
        // ESPN rejects day ranges but takes a whole month ("202610"), so two requests cover this month and the next.
        var months = new[] { from, from.AddMonths(1) };
        var responses = await Task.WhenAll(months.Select(month => GetOrNullAsync<EspnScoreboardResponse>(
            $"{Uri.EscapeDataString(leagueCode)}/scoreboard?dates={month.ToString("yyyyMM", CultureInfo.InvariantCulture)}&limit={MonthLimit}",
            $"fixtures for '{leagueCode}' in {month:yyyy-MM}",
            cancellationToken)));

        var matches = new List<Match>();
        string? leagueName = null;
        for (var i = 0; i < months.Length; i++)
        {
            if (responses[i] is not { } response)
            {
                return null;
            }

            var scoreboard = EspnScoreboardMapper.Map(response, leagueCode, months[i]);
            leagueName ??= scoreboard.League.Name;
            matches.AddRange(scoreboard.Matches);
        }

        return new LeagueFixtures(leagueCode, leagueName ?? leagueCode, matches.DistinctBy(m => m.Id).OrderBy(m => m.KickoffUtc).ToList());
    }

    public async Task<LeagueFixtures?> GetLeagueSeasonAsync(string leagueCode, DateOnly today, CancellationToken cancellationToken = default)
    {
        // ESPN takes a whole calendar year ("2026") and says which season is the current one. A season across the
        // new year (August to May) takes both years, each holding the end of one season and the start of another:
        // only the current season's matches are kept.
        var thisYear = await GetYearAsync(leagueCode, today.Year, cancellationToken);
        if (thisYear is null)
        {
            return null;
        }

        var season = thisYear.Leagues?.FirstOrDefault()?.Season;
        var extraYears = SeasonYears(season).Where(year => year != today.Year).ToList();
        var others = extraYears.Count == 0
            ? []
            : await Task.WhenAll(extraYears.Select(year => GetYearAsync(leagueCode, year, cancellationToken)));
        if (others.Any(other => other is null))
        {
            return null;
        }

        var responses = new List<EspnScoreboardResponse>(1 + others.Length) { thisYear };
        responses.AddRange(others.OfType<EspnScoreboardResponse>());

        var matches = responses
            .SelectMany(response => response.Events ?? [])
            // A match ESPN doesn't place in a season is kept rather than lost.
            .Where(e => season?.Year is not { } current || e.Season?.Year is not { } its || its == current)
            .Select(e => EspnScoreboardMapper.MapEvent(e, leagueCode))
            .OfType<Match>()
            .DistinctBy(m => m.Id)
            .OrderBy(m => m.KickoffUtc)
            .ToList();

        return new LeagueFixtures(leagueCode, EspnScoreboardMapper.MapLeague(thisYear, leagueCode).Name, matches);
    }

    private Task<EspnScoreboardResponse?> GetYearAsync(string leagueCode, int year, CancellationToken cancellationToken) =>
        GetOrNullAsync<EspnScoreboardResponse>(
            $"{Uri.EscapeDataString(leagueCode)}/scoreboard?dates={year.ToString(CultureInfo.InvariantCulture)}&limit={YearLimit}",
            $"season of '{leagueCode}' in {year}",
            cancellationToken);

    /// <summary>The calendar years a season runs through: one (Brazil, January to December) or two (August to May).</summary>
    private static IEnumerable<int> SeasonYears(EspnLeagueSeason? season) =>
        EspnScoreboardMapper.TryParseKickoff(season?.StartDate, out var start)
        && EspnScoreboardMapper.TryParseKickoff(season?.EndDate, out var end)
        && end >= start && end.Year - start.Year <= 1
            ? Enumerable.Range(start.Year, end.Year - start.Year + 1)
            : [];

    public async Task<TeamProfile?> GetTeamProfileAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default)
    {
        // Under a league's own code ESPN lists only that league's matches; "all" covers every competition
        // the team plays in (league, cups, Europe), which is what a team's page is about.
        var url = $"{AllCompetitions}/teams/{Uri.EscapeDataString(teamId)}/schedule";
        var what = $"schedule for team '{teamId}'";

        // Results and fixtures are two views of the same schedule; fetch both at once to cut cold load latency in half.
        var resultsTask = GetOrNullAsync<EspnScheduleResponse>(url, what, cancellationToken);
        var fixturesTask = GetOrNullAsync<EspnScheduleResponse>(url + "?fixture=true", what, cancellationToken);
        await Task.WhenAll(resultsTask, fixturesTask);

        var results = await resultsTask;
        if (results is null)
        {
            return null;
        }

        var fixtures = await fixturesTask;
        return EspnTeamMapper.MapProfile(results, fixtures ?? new EspnScheduleResponse(results.Team, []), leagueCode);
    }

    public async Task<PlayerProfile?> GetPlayerSummaryAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default)
    {
        var athlete = await GetOrNullAsync<EspnAthleteResponse>(AthleteUrl(leagueCode, playerId), $"player '{playerId}'", cancellationToken);
        return athlete is null || EspnAthleteMapper.Map(athlete, overview: null) is not { } player ? null : EspnCorrections.Apply(player);
    }

    private static string AthleteUrl(string leagueCode, string playerId) =>
        AthletesPath + $"{Uri.EscapeDataString(leagueCode)}/athletes/{Uri.EscapeDataString(playerId)}";

    public async Task<PlayerProfile?> GetPlayerProfileAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default)
    {
        var url = AthleteUrl(leagueCode, playerId);
        // The season's numbers per competition and previous seasons' logs load in parallel.
        var athleteTask = GetOrNullAsync<EspnAthleteResponse>(url, $"player '{playerId}'", cancellationToken);
        var overviewTask = GetOrNullAsync<EspnAthleteOverviewResponse>(url + "/overview", $"statistics of player '{playerId}'", cancellationToken);
        var historyTask = GetSeasonHistoryAsync(playerId, cancellationToken);
        await Task.WhenAll(athleteTask, overviewTask, historyTask);

        var athlete = await athleteTask;
        if (athlete is null)
        {
            return null;
        }

        var overview = await overviewTask;
        var profile = EspnAthleteMapper.Map(athlete, overview) is { } mapped ? EspnCorrections.Apply(mapped) : null;
        if (profile is null)
        {
            return null;
        }

        var history = await historyTask;
        return history.Count > 0 ? profile with { SeasonHistory = history } : profile;
    }

    /// <summary>The seasons before this one. Never worth losing the rest of the profile for: without an answer it goes on without them.</summary>
    private async Task<IReadOnlyList<PlayerSeasonHistory>> GetSeasonHistoryAsync(string playerId, CancellationToken cancellationToken)
    {
        if (histories.Get(playerId) is { } known)
        {
            return known;
        }

        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(HistoryPatience);
        try
        {
            using var log = await GetJsonOrNullAsync(
                $"https://{EspnRef.CoreHost}/v2/sports/soccer/athletes/{Uri.EscapeDataString(playerId)}/statisticslog", time.Token);
            var seasons = log is null ? [] : ReadSeasonLog(log.RootElement);

            var lines = new (int Year, int Apps, int Starts, int Goals, int Assists, int Yellows, int Reds)?[seasons.Count];
            await Parallel.ForEachAsync(
                Enumerable.Range(0, seasons.Count),
                new ParallelOptions { MaxDegreeOfParallelism = MaxParallelSeasons, CancellationToken = time.Token },
                async (i, ct) =>
                {
                    using var statistics = await GetJsonOrNullAsync(seasons[i].Url, ct);
                    lines[i] = statistics is null ? null : ReadSeasonStatLine(seasons[i].Year, statistics.RootElement);
                });

            var history = lines
                .OfType<(int Year, int Apps, int Starts, int Goals, int Assists, int Yellows, int Reds)>()
                .GroupBy(r => r.Year)
                .Select(g => new PlayerSeasonHistory(
                    $"{g.Key}-{(g.Key + 1) % 100:D2}",
                    g.Sum(x => x.Apps),
                    g.Sum(x => x.Starts),
                    g.Sum(x => x.Goals),
                    g.Sum(x => x.Assists),
                    g.Sum(x => x.Yellows),
                    g.Sum(x => x.Reds)))
                .Where(s => s.Appearances > 0 || s.Starts > 0)
                .OrderByDescending(s => s.Season, StringComparer.Ordinal)
                .ToList();

            // Only a complete answer gets here, "there is none" included. A failure is left for the next visit.
            histories.Set(playerId, history);
            return history;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
            && ex is HttpRequestException or JsonException or OperationCanceledException or ExecutionRejectedException)
        {
            return [];
        }
    }

    /// <returns>Null if there is no such thing there.</returns>
    private async Task<JsonDocument?> GetJsonOrNullAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(url, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
    }

    /// <summary>Where the totals of the five most recent earlier seasons are, without friendlies.</summary>
    private static List<(int Year, string Url)> ReadSeasonLog(JsonElement log)
    {
        if (!log.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var currentYear = DateTime.UtcNow.Month >= 7 ? DateTime.UtcNow.Year : DateTime.UtcNow.Year - 1;
        var targets = new List<(int Year, bool IsDomestic, string Url)>();
        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("season", out var seasonEl) || !seasonEl.TryGetProperty("$ref", out var refEl))
            {
                continue;
            }

            var seasonRef = refEl.GetString() ?? string.Empty;
            var parsed = ParseSeasonRef(seasonRef);
            if (parsed is not { } info || info.Year >= currentYear || info.League == "fifa.friendly")
            {
                continue;
            }

            if (!entry.TryGetProperty("statistics", out var statsArr) || statsArr.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            string? totalUrl = null;
            foreach (var st in statsArr.EnumerateArray())
            {
                if (st.TryGetProperty("type", out var tEl) && tEl.GetString() == "total"
                    && st.TryGetProperty("statistics", out var sObj)
                    && sObj.TryGetProperty("$ref", out var sRef))
                {
                    totalUrl = EspnRef.Follow(sRef.GetString());
                    break;
                }
            }

            if (totalUrl is not null)
            {
                var isDomestic = info.League.EndsWith(".1", StringComparison.Ordinal) || info.League.EndsWith(".2", StringComparison.Ordinal);
                targets.Add((info.Year, isDomestic, totalUrl));
            }
        }

        var recentYears = targets.Select(t => t.Year).Distinct().OrderByDescending(y => y).Take(5).ToHashSet();
        return targets
            .Where(t => recentYears.Contains(t.Year))
            // ESPN repeats the same `type=total` URL when a player changed clubs mid-season in a league.
            .DistinctBy(t => t.Url, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(t => t.Year)
            .ThenByDescending(t => t.IsDomestic)
            .Take(10)
            .Select(t => (t.Year, t.Url))
            .ToList();
    }

    private static (string League, int Year)? ParseSeasonRef(string url)
    {
        const string leagueMarker = "/leagues/";
        const string seasonMarker = "/seasons/";
        var lIdx = url.IndexOf(leagueMarker, StringComparison.OrdinalIgnoreCase);
        var sIdx = url.IndexOf(seasonMarker, StringComparison.OrdinalIgnoreCase);
        if (lIdx < 0 || sIdx <= lIdx) return null;

        var league = url[(lIdx + leagueMarker.Length)..sIdx];
        var afterSeason = url[(sIdx + seasonMarker.Length)..];
        var qIdx = afterSeason.IndexOfAny(['?', '/']);
        var yearStr = qIdx >= 0 ? afterSeason[..qIdx] : afterSeason;
        return int.TryParse(yearStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var year) && year is >= 2000 and <= 2100
            ? (league, year)
            : null;
    }

    private static (int Year, int Apps, int Starts, int Goals, int Assists, int Yellows, int Reds)? ReadSeasonStatLine(int year, JsonElement root)
    {
        if (!root.TryGetProperty("splits", out var splits) || !splits.TryGetProperty("categories", out var categories) || categories.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        int apps = 0, starts = 0, goals = 0, assists = 0, yellows = 0, reds = 0;
        foreach (var cat in categories.EnumerateArray())
        {
            if (!cat.TryGetProperty("stats", out var stats) || stats.ValueKind != JsonValueKind.Array) continue;
            foreach (var stat in stats.EnumerateArray())
            {
                var name = stat.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                if (name is null || !stat.TryGetProperty("value", out var vEl) || vEl.ValueKind != JsonValueKind.Number) continue;
                var val = (int)Math.Round(vEl.GetDouble());
                switch (name)
                {
                    case "appearances": apps = val; break;
                    case "starts": starts = val; break;
                    case "totalGoals": goals = val; break;
                    case "goalAssists": assists = val; break;
                    case "yellowCards": yellows = val; break;
                    case "redCards": reds = val; break;
                }
            }
        }

        return (year, apps, starts, goals, assists, yellows, reds);
    }

    /// <returns>Null if ESPN doesn't know the resource: it answers an unknown id with 404 (and some malformed ids with 400).</returns>
    private async Task<T?> GetOrNullAsync<T>(string url, string what, CancellationToken cancellationToken)
        where T : class
    {
        T? response;
        try
        {
            using var httpResponse = await httpClient.GetAsync(url, cancellationToken);
            if (httpResponse.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
            {
                return null;
            }

            httpResponse.EnsureSuccessStatusCode();
            response = await httpResponse.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
        }
        catch (Exception ex) when (IsProviderFailure(ex, cancellationToken))
        {
            throw new FootballDataProviderException($"Failed to fetch ESPN {what}.", ex);
        }

        return response ?? throw new FootballDataProviderException($"ESPN returned an empty {what}.");
    }

    // Polly resilience rejections (timeout, circuit breaker, rate limit), HTTP/JSON errors, non-JSON error pages,
    // and HttpClient timeouts (TaskCanceledException while our own token wasn't cancelled).
    private static bool IsProviderFailure(Exception ex, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && ex is HttpRequestException or JsonException or TaskCanceledException or ExecutionRejectedException or NotSupportedException;

    /// <summary>
    /// ESPN lets caches serve the scoreboard and match summaries up to 10 seconds old, which on top of our own
    /// polling made a goal or a whistle arrive half a minute late. A query value of our own makes every request
    /// a new address, so the answer comes fresh. Only for the scoreboards and summaries we poll ourselves.
    /// </summary>
    internal static string Fresh(string url) => $"{url}&_={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";

    /// <param name="espnDate">The date in ESPN's (US Eastern) calendar.</param>
    private async Task<LeagueScoreboard> FetchEspnDayAsync(string leagueCode, DateOnly espnDate)
    {
        var url = $"{Uri.EscapeDataString(leagueCode)}/scoreboard?dates={espnDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}";

        // Nothing can be in play on any other day, so what ESPN's caches have of it will do.
        if (Math.Abs(espnDate.DayNumber - DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime).DayNumber) <= 1)
        {
            url = Fresh(url);
        }

        EspnScoreboardResponse? response;
        try
        {
            response = await httpClient.GetFromJsonAsync<EspnScoreboardResponse>(url, JsonOptions);
        }
        // A TaskCanceledException means the HTTP timeout fired; Polly timeouts and open circuits throw
        // ExecutionRejectedException.
        catch (Exception ex) when (IsProviderFailure(ex, CancellationToken.None))
        {
            throw new FootballDataProviderException($"Failed to fetch ESPN scoreboard for '{leagueCode}' on ESPN date {espnDate:yyyy-MM-dd}.", ex);
        }

        // A day without matches has an empty list. An answer without one, such as an error sent with status 200, isn't a
        // day: taken for one, it would take all matches off the site, the ones in play included.
        if (response?.Events is null)
        {
            throw new FootballDataProviderException($"ESPN returned no list of matches for '{leagueCode}' on ESPN date {espnDate:yyyy-MM-dd}.");
        }

        return EspnScoreboardMapper.Map(response, leagueCode, espnDate);
    }
}
