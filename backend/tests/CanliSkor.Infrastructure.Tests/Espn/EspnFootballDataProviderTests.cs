using System.Net;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Espn;

namespace CanliSkor.Infrastructure.Tests.Espn;

public class EspnFootballDataProviderTests
{
    private static readonly Uri BaseAddress = new("https://espn.test/soccer/");

    [Fact]
    public async Task Requests_the_previous_and_the_same_espn_day()
    {
        var handler = new StubHandler(_ => Json(FixtureLoader.ReadJson("scoreboard-tur1-finished.json")));
        var provider = CreateProvider(handler);

        var scoreboard = await provider.GetScoreboardAsync("tur.1", new DateOnly(2026, 9, 20));

        Assert.Equal(
            ["https://espn.test/soccer/tur.1/scoreboard?dates=20260919", "https://espn.test/soccer/tur.1/scoreboard?dates=20260920"],
            handler.RequestUris.Select(WithoutCacheBuster));
        Assert.Equal(4, scoreboard.Matches.Count); // same response twice: no duplicates
        Assert.Equal(new DateOnly(2026, 9, 20), scoreboard.Date);
    }

    [Fact]
    public async Task Keeps_exactly_the_matches_kicking_off_on_the_istanbul_date()
    {
        // ESPN lists by US Eastern date. Previous ESPN day: one game moved to 23:00 UTC = 02:00 on the 20th in Istanbul.
        var previousDay = FixtureLoader.ReadJson("scoreboard-eng1-finished.json").Replace("2026-09-19T16:30Z", "2026-09-19T23:00Z");
        // Same ESPN day: two games moved to 21:30 UTC = 00:30 on the 21st in Istanbul.
        var sameDay = FixtureLoader.ReadJson("scoreboard-tur1-finished.json").Replace("2026-09-20T17:00Z", "2026-09-20T21:30Z");
        var provider = CreateProvider(new StubHandler(request =>
            Json(request.RequestUri!.Query.Contains("20260919") ? previousDay : sameDay)));

        var scoreboard = await provider.GetScoreboardAsync("tur.1", new DateOnly(2026, 9, 20));

        Assert.Equal(["401879270", "401888285", "401888287"], scoreboard.Matches.Select(m => m.Id).Order());
        Assert.Equal("401879270", scoreboard.Matches[0].Id); // ordered by kickoff
    }

    [Fact]
    public async Task Wraps_http_errors_in_provider_exception()
    {
        var provider = CreateProvider(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        var ex = await Assert.ThrowsAsync<FootballDataProviderException>(
            () => provider.GetScoreboardAsync("tur.1", new DateOnly(2026, 9, 20)));
        Assert.IsType<HttpRequestException>(ex.InnerException);
    }

    [Fact]
    public async Task Wraps_invalid_json_in_provider_exception()
    {
        var provider = CreateProvider(new StubHandler(_ => Json("<html>not json</html>")));

        await Assert.ThrowsAsync<FootballDataProviderException>(
            () => provider.GetScoreboardAsync("tur.1", new DateOnly(2026, 9, 20)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"code":500,"message":"Something went wrong"}""")]
    [InlineData("""{"leagues":[{"slug":"tur.1"}],"events":null}""")]
    public async Task An_error_sent_with_status_200_is_no_day_without_matches(string answer)
    {
        var provider = CreateProvider(new StubHandler(_ => Json(answer)));

        await Assert.ThrowsAsync<FootballDataProviderException>(() => provider.GetScoreboardAsync("tur.1", new DateOnly(2026, 9, 20)));
        await Assert.ThrowsAsync<FootballDataProviderException>(() => provider.GetMatchDetailAsync("tur.1", "401888285"));
    }

    [Fact]
    public async Task A_day_without_matches_is_an_empty_list()
    {
        var provider = CreateProvider(new StubHandler(_ => Json("""{"leagues":[{"slug":"tur.1"}],"events":[]}""")));

        Assert.Empty((await provider.GetScoreboardAsync("tur.1", new DateOnly(2026, 7, 15))).Matches);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(HttpStatusCode.BadGateway, false)]
    public async Task Being_turned_away_is_told_apart_from_being_down(HttpStatusCode status, bool isRefusal)
    {
        var provider = CreateProvider(new StubHandler(_ => new HttpResponseMessage(status)));

        var day = await Assert.ThrowsAsync<FootballDataProviderException>(() => provider.GetScoreboardAsync("tur.1", new DateOnly(2026, 9, 20)));
        var match = await Assert.ThrowsAsync<FootballDataProviderException>(() => provider.GetMatchDetailAsync("tur.1", "401888285"));

        Assert.Equal((isRefusal, isRefusal), (day.IsRefusal, match.IsRefusal));
    }

    [Fact]
    public async Task Does_not_wrap_caller_cancellation()
    {
        var provider = CreateProvider(new StubHandler(_ => Json("{}")));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetScoreboardAsync("tur.1", new DateOnly(2026, 9, 20), cts.Token));
    }

    [Fact]
    public async Task Requests_the_match_summary()
    {
        var handler = new StubHandler(_ => Json(FixtureLoader.ReadJson("summary-esp1-finished.json")));

        var detail = await CreateProvider(handler).GetMatchDetailAsync("esp.1", "401882858");

        Assert.Equal("https://espn.test/soccer/esp.1/summary?event=401882858", WithoutCacheBuster(Assert.Single(handler.RequestUris)));
        Assert.Equal("401882858", detail?.Match.Id);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task Unknown_match_is_null(HttpStatusCode status)
    {
        var provider = CreateProvider(new StubHandler(_ => new HttpResponseMessage(status)));

        Assert.Null(await provider.GetMatchDetailAsync("esp.1", "1"));
    }

    [Fact]
    public async Task Wraps_summary_server_errors_in_provider_exception()
    {
        var provider = CreateProvider(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        await Assert.ThrowsAsync<FootballDataProviderException>(() => provider.GetMatchDetailAsync("esp.1", "1"));
    }

    [Fact]
    public async Task Requests_the_team_roster()
    {
        var handler = new StubHandler(_ => Json(FixtureLoader.ReadJson("roster-tur1-besiktas.json")));

        var squad = await CreateProvider(handler).GetSquadAsync("tur.1", "1895");

        Assert.Equal("https://espn.test/soccer/tur.1/teams/1895/roster", Assert.Single(handler.RequestUris).ToString());
        Assert.Equal("Besiktas", squad?.TeamName);
    }

    [Fact]
    public async Task Unknown_team_is_null()
    {
        var provider = CreateProvider(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));

        Assert.Null(await provider.GetSquadAsync("tur.1", "999999"));
    }

    [Fact]
    public async Task Wraps_roster_server_errors_in_provider_exception()
    {
        var provider = CreateProvider(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        await Assert.ThrowsAsync<FootballDataProviderException>(() => provider.GetSquadAsync("tur.1", "1895"));
    }

    [Fact]
    public async Task Requests_results_then_fixtures_for_a_team()
    {
        var handler = new StubHandler(request => Json(FixtureLoader.ReadJson(
            request.RequestUri!.Query.Contains("fixture=true") ? "schedule-tur1-besiktas-fixtures.json" : "schedule-tur1-besiktas-results.json")));

        var team = await CreateProvider(handler).GetTeamProfileAsync("tur.1", "1895");

        Assert.Equal(
            // "all": every competition the team plays in, not just the league it was looked up in.
            ["https://espn.test/soccer/all/teams/1895/schedule", "https://espn.test/soccer/all/teams/1895/schedule?fixture=true"],
            handler.RequestUris.Select(u => u.ToString()));
        Assert.Equal(6, team?.RecentMatches.Count);
        Assert.Equal(28, team?.UpcomingMatches.Count);
    }

    [Fact]
    public async Task Requests_this_month_and_the_next_for_league_fixtures()
    {
        var handler = new StubHandler(_ => Json(FixtureLoader.ReadJson("scoreboard-tur1-scheduled.json")));

        var fixtures = await CreateProvider(handler).GetLeagueFixturesAsync("tur.1", new DateOnly(2026, 12, 20));

        Assert.Equal(
            ["https://espn.test/soccer/tur.1/scoreboard?dates=202612&limit=300", "https://espn.test/soccer/tur.1/scoreboard?dates=202701&limit=300"],
            handler.RequestUris.Select(u => u.ToString()));
        // The same response twice: every match once, in kickoff order.
        Assert.Equal(fixtures!.Matches.Select(m => m.Id).Distinct(), fixtures.Matches.Select(m => m.Id));
        Assert.Equal(fixtures.Matches.OrderBy(m => m.KickoffUtc), fixtures.Matches);
        Assert.NotEmpty(fixtures.Matches);
    }

    [Fact]
    public async Task Requests_both_years_of_a_season_across_the_new_year_and_keeps_only_its_matches()
    {
        static string Event(string id, string date, int season) => $$$"""
            {"id":"{{{id}}}","date":"{{{date}}}","season":{"year":{{{season}}}},"status":{"type":{"name":"STATUS_SCHEDULED","state":"pre"}},
             "competitions":[{"competitors":[
               {"homeAway":"home","team":{"id":"1","displayName":"Home","shortDisplayName":"Home"}},
               {"homeAway":"away","team":{"id":"2","displayName":"Away","shortDisplayName":"Away"}}]}]}
            """;
        static string Year(params string[] events) => $$$"""
            {"leagues":[{"name":"Turkish Super Lig","abbreviation":"Super Lig",
              "season":{"year":2026,"startDate":"2026-07-01T04:00Z","endDate":"2027-07-01T03:59Z"}}],
             "events":[{{{string.Join(",", events)}}}]}
            """;
        var handler = new StubHandler(request => Json(request.RequestUri!.Query.Contains("dates=2026&")
            // 2026 holds the end of last season and the start of this one.
            ? Year(Event("old", "2026-05-20T17:00Z", 2025), Event("aug", "2026-08-14T18:30Z", 2026), Event("oct", "2026-10-18T16:00Z", 2026))
            : Year(Event("may", "2027-05-23T18:00Z", 2026))));

        var season = await CreateProvider(handler).GetLeagueSeasonAsync("tur.1", new DateOnly(2026, 10, 18));

        Assert.Equal(
            ["https://espn.test/soccer/tur.1/scoreboard?dates=2026&limit=1000", "https://espn.test/soccer/tur.1/scoreboard?dates=2027&limit=1000"],
            handler.RequestUris.Select(u => u.ToString()));
        Assert.Equal(["aug", "oct", "may"], season?.Matches.Select(m => m.Id));
        Assert.Equal("Super Lig", season?.LeagueName);
    }

    [Fact]
    public async Task Requests_the_teams_of_a_league()
    {
        const string body = """
            {"sports":[{"leagues":[{"teams":[
              {"team":{"id":"432","displayName":"Galatasaray","shortDisplayName":"Galatasaray","logos":[{"href":"https://logo.test/432.png"}]}},
              {"team":{"id":"132335","displayName":"Amed SFK","shortDisplayName":"Amed SFK"}},
              {"team":{"displayName":"No id"}}
            ]}]}]}
            """;
        var handler = new StubHandler(_ => Json(body));

        var teams = await CreateProvider(handler).GetLeagueTeamsAsync("tur.1");

        Assert.Equal("https://espn.test/soccer/tur.1/teams?limit=500", Assert.Single(handler.RequestUris).ToString());
        Assert.Equal(
            [new Team("432", "Galatasaray", "Galatasaray", "https://logo.test/432.png"), new Team("132335", "Amed SFK", "Amed SFK", null)],
            teams?.Teams);
    }

    [Fact]
    public async Task Requests_standings_from_the_other_branch_of_the_api()
    {
        var handler = new StubHandler(_ => Json(FixtureLoader.ReadJson("standings-tur1.json")));

        var standings = await CreateProvider(handler).GetStandingsAsync("tur.1");

        Assert.Equal("https://espn.test/apis/v2/sports/soccer/tur.1/standings", Assert.Single(handler.RequestUris).ToString());
        Assert.Equal(18, standings?.Groups[0].Rows.Count);
    }

    [Fact]
    public async Task Earlier_seasons_of_a_player_are_loaded_once_not_with_every_renewal()
    {
        var handler = new StubHandler(Player);
        var histories = new EspnPlayerHistoryCache(TimeProvider.System);

        var first = await CreateProvider(handler, histories: histories).GetPlayerProfileAsync("tur.1", "9");
        Assert.Equal(["2024-25", "2023-24"], first!.SeasonHistory!.Select(season => season.Season));
        Assert.Equal((30, 11), (first.SeasonHistory![0].Appearances, first.SeasonHistory[0].Goals));
        Assert.Equal(5, handler.RequestUris.Count);

        var again = await CreateProvider(handler, histories: histories).GetPlayerProfileAsync("tur.1", "9");
        Assert.Equal(first.SeasonHistory, again!.SeasonHistory);
        Assert.Equal(7, handler.RequestUris.Count);
    }

    [Theory]
    [InlineData("statisticslog")]
    [InlineData("seasons/2023")]
    public async Task Without_an_answer_about_earlier_seasons_the_rest_of_the_profile_is_there(string down)
    {
        // What the request limit and the circuit breaker throw, too: neither is an HttpRequestException.
        var isDown = true;
        var handler = new StubHandler(request => isDown && request.RequestUri!.AbsoluteUri.Contains(down)
            ? throw new Polly.CircuitBreaker.BrokenCircuitException("circuit open")
            : Player(request));
        var histories = new EspnPlayerHistoryCache(TimeProvider.System);

        var player = await CreateProvider(handler, histories: histories).GetPlayerProfileAsync("tur.1", "9");
        Assert.Equal("Icardi", player!.Name);
        Assert.Null(player.SeasonHistory);

        // A failure isn't taken for "there is nothing".
        isDown = false;
        Assert.Equal(2, (await CreateProvider(handler, histories: histories).GetPlayerProfileAsync("tur.1", "9"))!.SeasonHistory!.Count);
    }

    private static HttpResponseMessage Player(HttpRequestMessage request)
    {
        const string core = "http://sports.core.api.espn.com/v2/sports/soccer/leagues/tur.1/seasons";
        var path = request.RequestUri!.AbsolutePath;
        return Json(path switch
        {
            _ when path.EndsWith("/statisticslog") => $$$"""
                {"entries":[
                  {"season":{"$ref":"{{{core}}}/2024"},"statistics":[{"type":"total","statistics":{"$ref":"{{{core}}}/2024/athletes/9/statistics"}}]},
                  {"season":{"$ref":"{{{core}}}/2023"},"statistics":[{"type":"total","statistics":{"$ref":"{{{core}}}/2023/athletes/9/statistics"}}]}]}
                """,
            _ when path.EndsWith("/statistics") => """
                {"splits":{"categories":[{"stats":[{"name":"appearances","value":30},{"name":"totalGoals","value":11}]}]}}
                """,
            _ when path.EndsWith("/overview") => "{}",
            _ => """{"athlete":{"id":"9","displayName":"Icardi"}}""",
        });
    }

    [Fact]
    public async Task Unknown_league_has_no_standings_and_unknown_team_no_profile()
    {
        var provider = CreateProvider(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)));

        Assert.Null(await provider.GetStandingsAsync("xxx.1"));
        Assert.Null(await provider.GetTeamProfileAsync("tur.1", "999999"));
    }

    [Fact]
    public async Task Wraps_polly_rejections_and_html_error_pages_as_provider_exceptions()
    {
        var timedOut = CreateProvider(new StubHandler(_ => throw new Polly.Timeout.TimeoutRejectedException("attempt timed out")));
        await Assert.ThrowsAsync<FootballDataProviderException>(() => timedOut.GetStandingsAsync("tur.1"));
        await Assert.ThrowsAsync<FootballDataProviderException>(() => timedOut.GetScoreboardAsync("tur.1", new DateOnly(2026, 10, 9)));

        var openCircuit = CreateProvider(new StubHandler(_ => throw new Polly.CircuitBreaker.BrokenCircuitException("circuit open")));
        await Assert.ThrowsAsync<FootballDataProviderException>(() => openCircuit.GetStandingsAsync("tur.1"));

        var htmlPage = CreateProvider(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body>Maintenance</body></html>", System.Text.Encoding.UTF8, "text/html"),
        }));
        await Assert.ThrowsAsync<FootballDataProviderException>(() => htmlPage.GetStandingsAsync("tur.1"));
    }

    private static EspnFootballDataProvider CreateProvider(HttpMessageHandler handler, TimeProvider? time = null, EspnDayCache? days = null, EspnPlayerHistoryCache? histories = null)
    {
        time ??= TimeProvider.System;
        return new(new HttpClient(handler) { BaseAddress = BaseAddress }, days ?? new EspnDayCache(time), histories ?? new EspnPlayerHistoryCache(time), time);
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The provider asks for several things at once.
            lock (RequestUris)
            {
                RequestUris.Add(request.RequestUri!);
            }

            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public void Polled_addresses_get_a_value_of_their_own_so_no_cache_answers_them()
    {
        var url = EspnFootballDataProvider.Fresh("tur.1/scoreboard?dates=20261017");

        Assert.Matches(@"^tur\.1/scoreboard\?dates=20261017&_=\d{13}$", url);
    }

    /// <summary>The address without the value that keeps caches out (see <see cref="EspnFootballDataProvider.Fresh"/>).</summary>
    private static string WithoutCacheBuster(Uri uri) => System.Text.RegularExpressions.Regex.Replace(uri.ToString(), @"&_=\d+$", "");
}
