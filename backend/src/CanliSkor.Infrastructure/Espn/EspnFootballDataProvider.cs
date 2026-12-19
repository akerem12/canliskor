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
internal sealed class EspnFootballDataProvider(HttpClient httpClient) : IFootballDataProvider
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

    /// <summary>
    /// ESPN files matches under their US Eastern date, so a 02:00 Istanbul kickoff (e.g. an evening game in Brazil)
    /// is listed under the previous day. An Istanbul day always lies within the previous and the same Eastern day,
    /// so we fetch both and keep the matches whose kickoff falls on the requested Istanbul date.
    /// </summary>
    public async Task<LeagueScoreboard> GetScoreboardAsync(string leagueCode, DateOnly date, CancellationToken cancellationToken = default)
    {
        // Both at once: two requests either way, and a day being browsed (or a goal being polled) arrives in half the time.
        var days = await Task.WhenAll(
            FetchEspnDayAsync(leagueCode, date.AddDays(-1), date, cancellationToken),
            FetchEspnDayAsync(leagueCode, date, date, cancellationToken));
        var (previousDay, sameDay) = (days[0], days[1]);

        var matches = previousDay.Matches.Concat(sameDay.Matches)
            .Where(m => IstanbulTime.DateOf(m.KickoffUtc) == date)
            .DistinctBy(m => m.Id)
            .OrderBy(m => m.KickoffUtc)
            .ToList();

        return sameDay with { Matches = matches };
    }

    public async Task<MatchDetail?> GetMatchDetailAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default)
    {
        var url = Fresh($"{Uri.EscapeDataString(leagueCode)}/summary?event={Uri.EscapeDataString(matchId)}");
        var response = await GetOrNullAsync<EspnSummaryResponse>(url, $"summary for match '{matchId}' in '{leagueCode}'", cancellationToken);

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

    public async Task<PlayerProfile?> GetPlayerProfileAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default)
    {
        var url = AthletesPath + $"{Uri.EscapeDataString(leagueCode)}/athletes/{Uri.EscapeDataString(playerId)}";
        // The season's numbers per competition are a page of their own; fetch both at once.
        var athleteTask = GetOrNullAsync<EspnAthleteResponse>(url, $"player '{playerId}'", cancellationToken);
        var overviewTask = GetOrNullAsync<EspnAthleteOverviewResponse>(url + "/overview", $"statistics of player '{playerId}'", cancellationToken);
        await Task.WhenAll(athleteTask, overviewTask);

        var athlete = await athleteTask;
        if (athlete is null)
        {
            return null;
        }

        var overview = await overviewTask;
        return EspnAthleteMapper.Map(athlete, overview) is { } profile ? EspnCorrections.Apply(profile) : null;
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
    /// ESPN lets caches serve the scoreboard and match summaries up to 7 seconds old, which on top of our own
    /// polling made a goal or a whistle arrive half a minute late. A query value of our own makes every request
    /// a new address, so the answer comes fresh. Only for the scoreboards and summaries we poll ourselves.
    /// </summary>
    internal static string Fresh(string url) => $"{url}&_={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";

    /// <param name="espnDate">The date in ESPN's (US Eastern) calendar.</param>
    /// <param name="date">The Istanbul date being assembled.</param>
    private async Task<LeagueScoreboard> FetchEspnDayAsync(string leagueCode, DateOnly espnDate, DateOnly date, CancellationToken cancellationToken)
    {
        var url = Fresh($"{Uri.EscapeDataString(leagueCode)}/scoreboard?dates={espnDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}");

        EspnScoreboardResponse? response;
        try
        {
            response = await httpClient.GetFromJsonAsync<EspnScoreboardResponse>(url, JsonOptions, cancellationToken);
        }
        // A TaskCanceledException without our token being cancelled means the HTTP timeout fired; Polly timeouts
        // and open circuits throw ExecutionRejectedException.
        catch (Exception ex) when (IsProviderFailure(ex, cancellationToken))
        {
            throw new FootballDataProviderException($"Failed to fetch ESPN scoreboard for '{leagueCode}' on ESPN date {espnDate:yyyy-MM-dd}.", ex);
        }

        if (response is null)
        {
            throw new FootballDataProviderException($"ESPN returned an empty scoreboard for '{leagueCode}' on ESPN date {espnDate:yyyy-MM-dd}.");
        }

        return EspnScoreboardMapper.Map(response, leagueCode, date);
    }
}
