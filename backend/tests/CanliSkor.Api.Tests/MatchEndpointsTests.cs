using CanliSkor.Core.Services;
using System.Net;
using System.Text.Json;
using CanliSkor.Api.Workers;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Api.Tests;

/// <summary>
/// Boots the real app in memory (real DI, endpoints, JSON settings) with the poller switched off,
/// a fixed clock and a seeded store — so we assert exactly what clients receive.
/// </summary>
public class MatchEndpointsTests : IClassFixture<MatchEndpointsTests.Factory>
{
    // 17:20 UTC = 20:20 in Istanbul.
    private static readonly DateTimeOffset Now = new(2026, 10, 9, 17, 20, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 10, 9);

    private readonly HttpClient _client;

    public MatchEndpointsTests(Factory factory)
    {
        _client = factory.CreateClient();
        var store = factory.Services.GetRequiredService<IMatchStore>();
        store.SetAsync(new ScoreboardSnapshot(
            new LeagueScoreboard(new League("tur.1", "Turkish Super Lig"), Today,
            [
                new Match("1", "tur.1", Now.AddMinutes(-20), MatchStatus.Live, "20'",
                    new Team("432", "Galatasaray", "Galatasaray", "https://logo/432.png"),
                    new Team("6870", "Kasimpasa", "Kasimpasa", null),
                    new Score(1, 0)),
                new Match("2", "tur.1", Now.AddHours(2), MatchStatus.Scheduled, null,
                    new Team("436", "Fenerbahce", "Fenerbahce", null),
                    new Team("1895", "Besiktas", "Besiktas", null),
                    null),
            ]),
            Now)).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Get_matches_returns_today_grouped_by_league_in_istanbul_time()
    {
        using var json = await GetJson("/api/matches");
        var root = json.RootElement;

        Assert.Equal("2026-10-09", root.GetProperty("date").GetString());
        var league = Assert.Single(root.GetProperty("leagues").EnumerateArray());
        Assert.Equal("tur.1", league.GetProperty("code").GetString());

        var matches = league.GetProperty("matches").EnumerateArray().ToList();
        Assert.Equal(2, matches.Count);

        var live = matches[0];
        Assert.Equal("Live", live.GetProperty("status").GetString());
        Assert.Equal("2026-10-09T20:00:00+03:00", live.GetProperty("kickoff").GetString());
        Assert.Equal("20'", live.GetProperty("clock").GetString());
        Assert.Equal("Galatasaray", live.GetProperty("homeTeam").GetProperty("name").GetString());
        Assert.Equal(1, live.GetProperty("score").GetProperty("home").GetInt32());
        Assert.Equal(0, live.GetProperty("score").GetProperty("away").GetInt32());

        var scheduled = matches[1];
        Assert.Equal("Scheduled", scheduled.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, scheduled.GetProperty("score").ValueKind);
    }

    [Fact]
    public async Task Todays_list_says_that_it_is_not_complete_yet()
    {
        // Only tur.1 is in the store, and nobody has asked for the others: the server has just started.
        using var json = await GetJson("/api/matches");
        var root = json.RootElement;

        Assert.Equal("Loading", root.GetProperty("completeness").GetString());
        var missing = root.GetProperty("missingLeagues").EnumerateArray().Select(code => code.GetString()).ToList();
        Assert.Contains("eng.1", missing);
        Assert.DoesNotContain("tur.1", missing);
    }

    [Fact]
    public async Task A_list_the_browser_has_already_is_not_sent_again()
    {
        using var first = await _client.GetAsync("/api/matches");
        Assert.Equal("private, no-cache", $"{first.Headers.CacheControl?.ToString().Replace("no-cache, private", "private, no-cache")}");
        var etag = Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(first.Headers.ETag);

        using var same = new HttpRequestMessage(HttpMethod.Get, "/api/matches");
        same.Headers.IfNoneMatch.Add(etag);
        using var second = await _client.SendAsync(same);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
        Assert.Empty(await second.Content.ReadAsByteArrayAsync());

        using var older = new HttpRequestMessage(HttpMethod.Get, "/api/matches");
        older.Headers.TryAddWithoutValidation("If-None-Match", "W/\"something-older\"");
        using var third = await _client.SendAsync(older);
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
    }

    [Fact]
    public async Task The_matches_of_several_favourites_come_in_one_answer()
    {
        using var response = await PostFeed("""{"teams":[{"leagueCode":"tur.1","teamId":"432"},{"leagueCode":"tur.1","teamId":"999"}],"leagues":["tur.1","xyz.9"]}""");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;

        Assert.Equal(["70", "80", "71", "81"], root.GetProperty("matches").EnumerateArray().Select(match => match.GetProperty("id").GetString()));
        Assert.Contains(root.GetProperty("competitions").EnumerateArray(), league =>
            league.GetProperty("code").GetString() == "uefa.champions" && league.GetProperty("name").GetString() == "UEFA Champions League");
        Assert.Equal("999", Assert.Single(root.GetProperty("missingTeams").EnumerateArray()).GetString());
        Assert.Equal("xyz.9", Assert.Single(root.GetProperty("missingLeagues").EnumerateArray()).GetString());
    }

    [Theory]
    [InlineData("""{"teams":[{"leagueCode":"tur.1","teamId":"../squad"}]}""")]
    [InlineData("""{"teams":[{"teamId":"432"}]}""")]
    [InlineData("""{"teams":[null]}""")]
    [InlineData("""{"leagues":[""]}""")]
    [InlineData("""{"leagues":[null]}""")]
    public async Task A_malformed_list_of_favourites_is_refused(string body)
    {
        using var response = await PostFeed(body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task There_is_a_most_of_favourites_in_one_request()
    {
        var teams = string.Join(',', Enumerable.Range(1, 201).Select(id => $$"""{"leagueCode":"tur.1","teamId":"{{id}}"}"""));
        using var response = await PostFeed($$"""{"teams":[{{teams}}]}""");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var nothing = await PostFeed("{}");
        Assert.Equal(HttpStatusCode.OK, nothing.StatusCode);
    }

    [Fact]
    public async Task Who_a_player_is_and_plays_for_is_answered_for_a_few_at_once()
    {
        using var response = await PostPlayers("""{"players":[{"playerId":"9","leagueCode":"tur.1"},{"playerId":"404","leagueCode":"tur.1"},{"playerId":"9","leagueCode":"xyz.9"}]}""");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var player = Assert.Single(json.RootElement.GetProperty("players").EnumerateArray());
        Assert.Equal(("9", "Icardi", "432"), (player.GetProperty("playerId").GetString(), player.GetProperty("name").GetString(), player.GetProperty("team").GetProperty("id").GetString()));

        // Nobody: only whether there are ratings.
        using var nobody = await PostPlayers("""{"players":[]}""");
        Assert.Equal("""{"players":[],"ratings":true}""", await nobody.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Players_that_cannot_exist_or_too_many_at_once_are_refused()
    {
        var many = string.Join(',', Enumerable.Range(1, 11).Select(id => $$"""{"playerId":"{{id}}","leagueCode":"tur.1"}"""));
        foreach (var players in new[] { "null", """{"playerId":"../squad","leagueCode":"tur.1"}""", """{"playerId":"9"}""", many })
        {
            using var response = await PostPlayers($$"""{"players":[{{players}}]}""");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    private Task<HttpResponseMessage> PostPlayers(string body) =>
        _client.PostAsync("/api/players", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

    private Task<HttpResponseMessage> PostFeed(string body) =>
        _client.PostAsync("/api/matches/feed", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

    [Fact]
    public async Task Get_live_returns_only_in_play_matches()
    {
        using var json = await GetJson("/api/matches/live");

        var league = Assert.Single(json.RootElement.EnumerateArray());
        var match = Assert.Single(league.GetProperty("matches").EnumerateArray());
        Assert.Equal("1", match.GetProperty("id").GetString());
    }

    [Fact]
    public async Task Get_matches_for_another_day_loads_it_on_demand()
    {
        using var json = await GetJson("/api/matches?date=2026-10-04");

        Assert.Equal("2026-10-04", json.RootElement.GetProperty("date").GetString());
        var league = Assert.Single(json.RootElement.GetProperty("leagues").EnumerateArray());
        var match = Assert.Single(league.GetProperty("matches").EnumerateArray());
        Assert.Equal("Finished", match.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Get_matches_rejects_dates_more_than_a_week_away()
    {
        var response = await _client.GetAsync("/api/matches?date=2026-12-25");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("date", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Get_match_detail_returns_events_and_stats()
    {
        using var json = await GetJson("/api/leagues/tur.1/matches/77");
        var root = json.RootElement;

        Assert.Equal("77", root.GetProperty("match").GetProperty("id").GetString());
        Assert.Equal("2026-10-09T20:00:00+03:00", root.GetProperty("match").GetProperty("kickoff").GetString());

        var goal = Assert.Single(root.GetProperty("events").EnumerateArray());
        Assert.Equal("PenaltyGoal", goal.GetProperty("type").GetString());
        Assert.Equal("Home", goal.GetProperty("side").GetString());
        Assert.Equal("12'", goal.GetProperty("clock").GetString());
        Assert.Equal("Icardi", goal.GetProperty("player").GetString());
        Assert.Equal("9", goal.GetProperty("playerId").GetString());
        Assert.Equal(JsonValueKind.Null, goal.GetProperty("relatedPlayer").ValueKind);
        Assert.Equal(JsonValueKind.Null, goal.GetProperty("relatedPlayerId").ValueKind);
        // No odds posted for this match.
        Assert.Equal(JsonValueKind.Null, root.GetProperty("match").GetProperty("odds").ValueKind);

        var stat = Assert.Single(root.GetProperty("stats").EnumerateArray());
        Assert.Equal("Possession", stat.GetProperty("type").GetString());
        Assert.Equal(61.5, stat.GetProperty("home").GetDouble());
        Assert.Equal(Now, root.GetProperty("lastUpdatedUtc").GetDateTimeOffset());
    }

    [Fact]
    public async Task Get_match_detail_returns_match_info_and_previous_meetings()
    {
        using var json = await GetJson("/api/leagues/tur.1/matches/77");

        var info = json.RootElement.GetProperty("info");
        Assert.Equal("RAMS Park", info.GetProperty("venue").GetString());
        Assert.Equal("Istanbul", info.GetProperty("city").GetString());
        Assert.Equal("Halil Umut Meler", info.GetProperty("referee").GetString());
        Assert.Equal(JsonValueKind.Null, info.GetProperty("attendance").ValueKind);

        var meeting = Assert.Single(json.RootElement.GetProperty("previousMeetings").EnumerateArray());
        Assert.Equal("2026-02-22T20:00:00+03:00", meeting.GetProperty("kickoff").GetString());
        Assert.Equal("2025-26 Turkish Super Lig", meeting.GetProperty("competition").GetString());
        Assert.Equal("Fenerbahce", meeting.GetProperty("homeTeam").GetProperty("name").GetString());
        Assert.Equal(3, meeting.GetProperty("score").GetProperty("away").GetInt32());
    }

    [Fact]
    public async Task Get_match_detail_returns_lineups()
    {
        using var json = await GetJson("/api/leagues/tur.1/matches/77");
        var home = json.RootElement.GetProperty("lineups").GetProperty("home");

        Assert.Equal("4-4-2", home.GetProperty("formation").GetString());
        Assert.Equal("#fdb912", home.GetProperty("shirtColor").GetString());
        Assert.Equal(2, home.GetProperty("rows").GetArrayLength());

        var striker = home.GetProperty("rows")[1][0];
        Assert.Equal("Icardi", striker.GetProperty("name").GetString());
        Assert.Equal("9", striker.GetProperty("jersey").GetString());
        Assert.Equal("Forward", striker.GetProperty("position").GetString());
        Assert.Equal("80'", striker.GetProperty("wentOffAt").GetString());
        Assert.Equal(1, striker.GetProperty("stats").GetProperty("goals").GetInt32());

        // The match is live at 20'.
        Assert.Equal(20, striker.GetProperty("minutesPlayed").GetInt32());

        var unused = Assert.Single(home.GetProperty("bench").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, unused.GetProperty("position").ValueKind);
        Assert.Equal(JsonValueKind.Null, unused.GetProperty("minutesPlayed").ValueKind);
    }

    [Theory]
    [InlineData("/api/leagues/tur.1/matches/404")] // unknown to the provider
    [InlineData("/api/leagues/ger.1/matches/77")]  // league not followed
    [InlineData("/api/leagues/tur.1/matches/abc")] // not an ESPN id
    public async Task Get_match_detail_returns_404_for_unknown_matches(string url)
    {
        var response = await _client.GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_standings_returns_the_table()
    {
        using var json = await GetJson("/api/leagues/tur.1/standings");
        var root = json.RootElement;

        Assert.Equal("Turkish Super Lig", root.GetProperty("leagueName").GetString());
        var row = Assert.Single(Assert.Single(root.GetProperty("groups").EnumerateArray()).GetProperty("rows").EnumerateArray());
        Assert.Equal(1, row.GetProperty("rank").GetInt32());
        Assert.Equal("Galatasaray", row.GetProperty("team").GetProperty("name").GetString());
        Assert.Equal(16, row.GetProperty("points").GetInt32());
        Assert.Equal(11, row.GetProperty("goalDifference").GetInt32());
        Assert.Equal("Champions League", row.GetProperty("note").GetString());
    }

    [Fact]
    public async Task Search_finds_teams_by_name_ignoring_accents()
    {
        using var json = await GetJson("/api/teams/search?q=besik");

        var result = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal("Beşiktaş", result.GetProperty("team").GetProperty("name").GetString());
        Assert.Equal("1895", result.GetProperty("team").GetProperty("id").GetString());
        Assert.Equal("tur.1", result.GetProperty("league").GetProperty("code").GetString());
        Assert.Equal("Turkish Super Lig", result.GetProperty("league").GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("/api/teams/search")]
    [InlineData("/api/teams/search?q=b")]
    [InlineData("/api/teams/search?q=zzzz")]
    public async Task Search_without_a_usable_query_or_a_match_is_empty(string url)
    {
        using var json = await GetJson(url);

        Assert.Equal(0, json.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task Get_league_fixtures_returns_only_matches_still_to_play()
    {
        using var json = await GetJson("/api/leagues/tur.1/fixtures");
        var root = json.RootElement;

        Assert.Equal("Turkish Super Lig", root.GetProperty("leagueName").GetString());
        var fixture = Assert.Single(root.GetProperty("matches").EnumerateArray());
        Assert.Equal("81", fixture.GetProperty("id").GetString());
        Assert.Equal("RAMS Park", fixture.GetProperty("venue").GetString());

        var odds = fixture.GetProperty("odds");
        Assert.Equal(1.45m, odds.GetProperty("home").GetDecimal());
        Assert.Equal(4.20m, odds.GetProperty("draw").GetDecimal());
        Assert.Equal(6.50m, odds.GetProperty("away").GetDecimal());
        Assert.Equal("Home", odds.GetProperty("favorite").GetString());
        Assert.Equal("DraftKings", odds.GetProperty("provider").GetString());
        Assert.Equal("2026-10-16T20:00:00+03:00", fixture.GetProperty("kickoff").GetString());
    }

    [Fact]
    public async Task Get_league_season_returns_played_matches_too()
    {
        using var json = await GetJson("/api/leagues/tur.1/season");

        Assert.Equal(["80", "81"], json.RootElement.GetProperty("matches").EnumerateArray().Select(m => m.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Get_team_returns_profile_results_and_fixtures()
    {
        using var json = await GetJson("/api/leagues/tur.1/teams/432");
        var root = json.RootElement;

        Assert.Equal("Galatasaray", root.GetProperty("team").GetProperty("name").GetString());
        Assert.Equal("1st in Turkish Super Lig", root.GetProperty("standingSummary").GetString());
        Assert.Equal("RAMS Park", root.GetProperty("stadium").GetString());

        var result = Assert.Single(root.GetProperty("recentMatches").EnumerateArray());
        Assert.Equal("Finished", result.GetProperty("status").GetString());
        Assert.Equal(2, result.GetProperty("score").GetProperty("home").GetInt32());

        var fixture = Assert.Single(root.GetProperty("upcomingMatches").EnumerateArray());
        Assert.Equal("2026-10-16T20:00:00+03:00", fixture.GetProperty("kickoff").GetString());
        Assert.Equal(JsonValueKind.Null, fixture.GetProperty("score").ValueKind);
        Assert.Equal("uefa.champions", fixture.GetProperty("leagueCode").GetString());
        Assert.Equal("UEFA Champions League", root.GetProperty("competitions")[1].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Get_live_standings_returns_the_table_with_the_matches_in_play()
    {
        using var app = new Factory();
        await app.Services.GetRequiredService<IMatchStore>().SetAsync(new ScoreboardSnapshot(
            new LeagueScoreboard(new League("esp.1", "LALIGA"), Today, [StubFootballDataProvider.SpanishMatch]), Now));

        using var json = JsonDocument.Parse(await app.CreateClient().GetStringAsync("/api/leagues/esp.1/standings/live"));

        var rows = json.RootElement.GetProperty("groups")[0].GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(["86", "83"], rows.Select(row => row.GetProperty("row").GetProperty("team").GetProperty("id").GetString()));
        Assert.Equal([1, -1], rows.Select(row => row.GetProperty("change").GetInt32()));
        Assert.Equal((3, 1, "Champions League", true), (
            rows[0].GetProperty("row").GetProperty("points").GetInt32(), rows[0].GetProperty("row").GetProperty("rank").GetInt32(),
            rows[0].GetProperty("row").GetProperty("note").GetString(), rows[0].GetProperty("isLive").GetBoolean()));
        Assert.Equal("90", Assert.Single(json.RootElement.GetProperty("counted").EnumerateArray()).GetProperty("id").GetString());
        Assert.Empty(json.RootElement.GetProperty("notCounted").EnumerateArray());
    }

    [Theory]
    [InlineData("tur.1")]   // its matches don't say which part of the season they are
    [InlineData("eng.1")]   // nothing on
    [InlineData("ger.1")]   // not followed
    public async Task Without_a_live_table_there_is_no_content(string league)
    {
        using var response = await _client.GetAsync($"/api/leagues/{league}/standings/live");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Get_analysis_returns_the_shots_which_the_detail_does_not_carry()
    {
        using var json = await GetJson("/api/leagues/tur.1/matches/77/analysis");

        Assert.Equal("Commentary", json.RootElement.GetProperty("source").GetString());
        var actions = json.RootElement.GetProperty("actions").EnumerateArray().ToList();
        Assert.Equal(["ShotBlocked", "Corner"], actions.Select(a => a.GetProperty("type").GetString()));
        Assert.Equal(("Away", "8'", "Dzeko", 84.5, 0.12), (
            actions[0].GetProperty("side").GetString(), actions[0].GetProperty("clock").GetString(), actions[0].GetProperty("player").GetString(),
            actions[0].GetProperty("x").GetDouble(), actions[0].GetProperty("expectedGoals").GetDouble()));
        Assert.Equal(JsonValueKind.Null, actions[1].GetProperty("x").ValueKind);

        using var detail = await GetJson("/api/leagues/tur.1/matches/77");
        Assert.False(detail.RootElement.TryGetProperty("timeline", out _));

        // It says who was on top instead, minute by minute.
        var momentum = detail.RootElement.GetProperty("momentum");
        Assert.Equal((AttackMomentum.Version, "Commentary", false), (
            momentum.GetProperty("version").GetString(), momentum.GetProperty("source").GetString(), momentum.GetProperty("hasPossession").GetBoolean()));
        Assert.Equal(["ShotBlocked", "Corner"], momentum.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("type").GetString()));
        var half = momentum.GetProperty("halves")[0];
        Assert.Equal((0, 45), (half.GetProperty("after").GetInt32(), half.GetProperty("regular").GetInt32()));
        Assert.Equal(1.5 + 0.5, half.GetProperty("away")[7].GetDouble());
        Assert.Equal(half.GetProperty("home").GetArrayLength(), half.GetProperty("away").GetArrayLength());
    }

    [Fact]
    public async Task A_match_can_be_opened_as_a_calendar_entry()
    {
        using var response = await _client.GetAsync("/api/leagues/tur.1/matches/77/calendar.ics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("text/calendar", "utf-8"), (response.Content.Headers.ContentType!.MediaType, response.Content.Headers.ContentType.CharSet));
        // An attachment would only be saved on an iPhone.
        Assert.Equal(("inline", "canliskor-77.ics"), (
            response.Content.Headers.ContentDisposition!.DispositionType, response.Content.Headers.ContentDisposition.FileName?.Trim('"')));
        Assert.Contains("UID:match-77@canliskor\r\n", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var unknown = await _client.GetAsync("/api/leagues/tur.1/matches/404/calendar.ics");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task Teams_that_have_hardly_played_are_not_compared()
    {
        using var json = await GetJson("/api/leagues/tur.1/matches/77/comparison");

        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("home").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("away").ValueKind);
    }

    [Theory]
    [InlineData("/api/leagues/tur.1/matches/78/analysis")]
    [InlineData("/api/leagues/ger.1/matches/77/analysis")]
    [InlineData("/api/leagues/tur.1/matches/abc/analysis")]
    [InlineData("/api/leagues/tur.1/matches/78/comparison")]
    public async Task Get_analysis_and_comparison_return_404_when_unknown(string url)
    {
        using var response = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/leagues/ger.1/standings")]   // league not followed
    [InlineData("/api/leagues/eng.1/standings")]   // unknown to the provider
    [InlineData("/api/leagues/ger.1/fixtures")]    // league not followed
    [InlineData("/api/leagues/ger.1/season")]      // league not followed
    [InlineData("/api/leagues/tur.1/teams/404")]   // unknown team
    [InlineData("/api/leagues/tur.1/teams/abc")]   // not an ESPN id
    public async Task Get_standings_and_team_return_404_when_unknown(string url)
    {
        var response = await _client.GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_competitions_returns_followed_leagues_with_names()
    {
        using var json = await GetJson("/api/competitions");

        var first = json.RootElement[0];
        Assert.Equal("tur.1", first.GetProperty("code").GetString());
        Assert.Equal("Turkish Super Lig", first.GetProperty("name").GetString());
        Assert.Equal(14, json.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task Get_squad_returns_the_players()
    {
        using var json = await GetJson("/api/leagues/tur.1/teams/432/squad");
        var root = json.RootElement;

        Assert.Equal("432", root.GetProperty("teamId").GetString());
        Assert.Equal("Galatasaray", root.GetProperty("teamName").GetString());
        Assert.Equal(Now, root.GetProperty("lastUpdatedUtc").GetDateTimeOffset());

        var players = root.GetProperty("players");
        Assert.Equal(3, players.GetArrayLength());
        Assert.Equal("Icardi", players[1].GetProperty("name").GetString());
        Assert.Equal("9", players[1].GetProperty("jersey").GetString());
        Assert.Equal("Forward", players[1].GetProperty("position").GetString());
        Assert.Equal(33, players[1].GetProperty("age").GetInt32());
        Assert.Equal("Argentina", players[1].GetProperty("nationality").GetString());
        Assert.Equal("https://flags/arg.png", players[1].GetProperty("flagUrl").GetString());
        Assert.Equal(7, players[1].GetProperty("season").GetProperty("appearances").GetInt32());
        Assert.Equal(5, players[1].GetProperty("season").GetProperty("goals").GetInt32());
        Assert.Equal(2, players[1].GetProperty("season").GetProperty("assists").GetInt32());
        Assert.Equal(JsonValueKind.Null, players[2].GetProperty("season").ValueKind);
        Assert.Equal(JsonValueKind.Null, players[2].GetProperty("position").ValueKind);
    }

    [Theory]
    [InlineData("/api/leagues/tur.1/teams/404/squad")] // unknown to the provider
    [InlineData("/api/leagues/ger.1/teams/432/squad")] // league not followed
    [InlineData("/api/leagues/tur.1/teams/abc/squad")] // not an ESPN id
    public async Task Get_squad_returns_404_for_unknown_teams(string url)
    {
        var response = await _client.GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_player_returns_the_profile_and_season_statistics()
    {
        using var json = await GetJson("/api/leagues/tur.1/players/9");
        var root = json.RootElement;

        Assert.Equal("Icardi", root.GetProperty("name").GetString());
        Assert.Equal("Forward", root.GetProperty("position").GetString());
        Assert.Equal(181, root.GetProperty("heightCm").GetInt32());
        Assert.Equal("Galatasaray", root.GetProperty("team").GetProperty("name").GetString());
        Assert.Equal(Now, root.GetProperty("lastUpdatedUtc").GetDateTimeOffset());

        var league = Assert.Single(root.GetProperty("competitions").EnumerateArray());
        Assert.Equal("2026-27 Turkish Super Lig", league.GetProperty("name").GetString());
        Assert.Equal(5, league.GetProperty("starts").GetInt32());
        Assert.Equal(1, league.GetProperty("substituteAppearances").GetInt32());
        Assert.Equal(4, league.GetProperty("goals").GetInt32());
        // Not a goalkeeper.
        Assert.Equal(JsonValueKind.Null, league.GetProperty("saves").ValueKind);
    }

    [Fact]
    public async Task Get_expected_lineups_is_empty_for_a_match_that_has_its_line_ups()
    {
        using var json = await GetJson("/api/leagues/tur.1/matches/77/expected-lineups");

        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("home").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("away").ValueKind);
    }

    [Fact]
    public async Task Get_expected_lineups_returns_404_for_unknown_matches()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/leagues/tur.1/matches/404/expected-lineups")).StatusCode);
    }

    [Theory]
    [InlineData("/api/leagues/ger.1/players/9")]     // league not followed
    [InlineData("/api/leagues/tur.1/players/404")]   // unknown player
    [InlineData("/api/leagues/tur.1/players/abc")]   // not an ESPN id
    public async Task Get_player_returns_404_for_unknown_players(string url)
    {
        var response = await _client.GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_leagues_returns_followed_league_codes_in_order()
    {
        using var json = await GetJson("/api/leagues");

        Assert.Equal(
            ["tur.1", "eng.1", "esp.1", "uefa.champions", "uefa.europa", "uefa.europa.conf", "uefa.nations", "conmebol.libertadores", "conmebol.sudamericana", "arg.1", "bra.1", "col.1", "chi.1", "fifa.friendly"],
            json.RootElement.EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Get_leaders_returns_scorers_and_assisters()
    {
        using var json = await GetJson("/api/leagues/tur.1/leaders");
        var root = json.RootElement;

        Assert.Equal("tur.1", root.GetProperty("leagueCode").GetString());
        Assert.Equal("Turkish Super Lig", root.GetProperty("leagueName").GetString());
        Assert.Equal(Now, root.GetProperty("lastUpdatedUtc").GetDateTimeOffset());

        var scorer = Assert.Single(root.GetProperty("scorers").EnumerateArray());
        Assert.Equal("9", scorer.GetProperty("playerId").GetString());
        Assert.Equal("Icardi", scorer.GetProperty("playerName").GetString());
        Assert.Equal("Galatasaray", scorer.GetProperty("team").GetProperty("name").GetString());
        Assert.Equal(15, scorer.GetProperty("goals").GetInt32());
        Assert.Equal(2, scorer.GetProperty("assists").GetInt32());

        var assister = Assert.Single(root.GetProperty("assisters").EnumerateArray());
        Assert.Equal("268478", assister.GetProperty("playerId").GetString());
        Assert.Equal("Gabriel Sara", assister.GetProperty("playerName").GetString());
        Assert.Equal(7, assister.GetProperty("assists").GetInt32());
    }

    [Theory]
    [InlineData("/api/leagues/ger.1/leaders")]
    [InlineData("/api/leagues/unknown/leaders")]
    public async Task Get_leaders_returns_404_for_unknown_or_unfollowed_leagues(string url)
    {
        var response = await _client.GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_player_form_returns_the_season_and_the_latest_matches()
    {
        using var json = await GetJson("/api/leagues/tur.1/players/9/form");
        var root = json.RootElement;

        Assert.Equal("tur.1", root.GetProperty("leagueCode").GetString());
        Assert.Equal(4, root.GetProperty("season").GetProperty("goals").GetInt32());
        Assert.Equal(480, root.GetProperty("season").GetProperty("minutes").GetInt32());
        // Not counted there, which isn't zero.
        Assert.Equal(JsonValueKind.Null, root.GetProperty("season").GetProperty("duels").ValueKind);
        Assert.Equal(1, root.GetProperty("lastFive").GetProperty("matches").GetInt32());

        var played = Assert.Single(root.GetProperty("matches").EnumerateArray());
        Assert.Equal("80", played.GetProperty("match").GetProperty("id").GetString());
        Assert.Equal("432", played.GetProperty("teamId").GetString());
        Assert.Equal(75, played.GetProperty("numbers").GetProperty("minutes").GetInt32());
    }

    [Theory]
    [InlineData("/api/leagues/tur.1/players/404/form")]
    [InlineData("/api/leagues/ger.1/players/9/form")]
    [InlineData("/api/leagues/tur.1/players/9x/form")]
    [InlineData("/api/leagues/ger.1/leaders/rates")]
    [InlineData("/api/leagues/tur.1/leaders/0")]
    [InlineData("/api/leagues/tur.1/leaders/anything")]
    [InlineData("/api/leagues/ger.1/standings/form")]
    public async Task Numbers_of_what_is_not_known_are_not_found(string url) =>
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(url)).StatusCode);

    [Fact]
    public async Task Get_further_leaders_returns_two_boards()
    {
        using var json = await GetJson("/api/leagues/tur.1/leaders/rates");

        var board = json.RootElement.GetProperty("boards")[0];
        Assert.Equal("GoalsPer90", board.GetProperty("kind").GetString());
        Assert.Equal(510, board.GetProperty("minMinutes").GetInt32());
        var entry = Assert.Single(board.GetProperty("entries").EnumerateArray());
        Assert.Equal(0.75, entry.GetProperty("value").GetDouble());
        Assert.Equal(("Icardi", 5, 600), (entry.GetProperty("playerName").GetString(), entry.GetProperty("total").GetInt32(), entry.GetProperty("minutes").GetInt32()));
        Assert.Equal("Galatasaray", entry.GetProperty("team").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Get_team_form_answers_without_groups_before_the_first_result()
    {
        using var json = await GetJson("/api/leagues/esp.1/standings/form");

        Assert.Equal("esp.1", json.RootElement.GetProperty("leagueCode").GetString());
        Assert.Empty(json.RootElement.GetProperty("groups").EnumerateArray());
    }

    private async Task<JsonDocument> GetJson(string url)
    {
        var response = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    public class Factory : WebApplicationFactory<Program>
    {
        // Whatever key this computer has in its settings, tests must not find it.
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) =>
            builder.UseSetting("API_FOOTBALL_KEY", "").ConfigureTestServices(services =>
            {
                // No background polling (and no calls to ESPN) during tests.
                var worker = services.Single(d => d.ImplementationType == typeof(ScoreboardPollingWorker));
                services.Remove(worker);
                // And no notifications sent to anyone.
                services.Remove(services.Single(d => d.ImplementationType == typeof(MatchNotificationWorker)));
                services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
                // Browsing other days may call the provider: never let tests reach ESPN.
                services.AddScoped<IFootballDataProvider, StubFootballDataProvider>();
                // Nor the sites the photos and player statistics come from.
                services.AddSingleton<IMatchDetailEnricher, StubMatchDetailEnricher>();
                services.AddSingleton<IExpectedGoalsSource, StubExpectedGoals>();
                services.AddSingleton<IPlayerNumbersSource, StubPlayerNumbers>();
                // Nor the Formula 1 source.
                services.AddSingleton<IFormula1DataProvider, StubFormula1DataProvider>();
                services.AddSingleton<IFormula1CareerProvider, StubFormula1Extras>();
                services.AddSingleton<IFormula1PictureProvider, StubFormula1Extras>();
                // The in-memory server has no connections, so a test says where its request comes from.
                services.AddSingleton<IStartupFilter, TestPeer>();
            });
    }
}

internal sealed class StubMatchDetailEnricher : IMatchDetailEnricher
{
    public Task<MatchDetail> EnrichAsync(MatchDetail detail, CancellationToken cancellationToken = default) => Task.FromResult(detail);

    public MatchDetail AddKnown(MatchDetail detail) => detail;

    public bool IsLoading(MatchDetail detail) => false;
}

/// <summary>Only player 9, in match 80.</summary>
internal sealed class StubPlayerNumbers : IPlayerNumbersSource
{
    public Task<PlayerSeasonNumbers?> GetSeasonAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default) =>
        Task.FromResult(playerId != "9" ? null : new PlayerSeasonNumbers(new PlayerNumbers(6, 5, 480, Goals: 4), [("80", "432")]));

    public Task<PlayerNumbers?> GetMatchAsync(Match match, string teamId, string playerId, CancellationToken cancellationToken = default) =>
        Task.FromResult<PlayerNumbers?>(new PlayerNumbers(1, 1, 75, Goals: 1));

    public Task<LeaderBoards?> GetBoardsAsync(string leagueCode, BoardGroup group, IReadOnlyList<Team> teams, CancellationToken cancellationToken = default) =>
        Task.FromResult<LeaderBoards?>(new LeaderBoards(leagueCode,
            [new LeaderBoard(BoardKind.GoalsPer90, [new BoardEntry("9", "Icardi", teams[0], PlayerPosition.Forward, 0.75, 5, 600)], 510)]));
}

internal sealed class StubExpectedGoals : IExpectedGoalsSource
{
    public Task<MatchTimeline> AddAsync(Match match, MatchTimeline timeline, CancellationToken cancellationToken = default) =>
        Task.FromResult(timeline with { Actions = [.. timeline.Actions.Select(a => a.Id is null ? a : a with { ExpectedGoals = 0.12 })] });
}

/// <summary>
/// Any day: one finished match for tur.1, nothing for the other leagues. Details: only match 77 of tur.1.
/// Squads: only team 432 of tur.1. Players: only 9.
/// </summary>
internal sealed class StubFootballDataProvider : IFootballDataProvider
{
    /// <summary>Told the league of every scoreboard asked for.</summary>
    public Action<string>? Asked { get; init; }

    public Task<MatchDetail?> GetMatchDetailAsync(string leagueCode, string matchId, CancellationToken cancellationToken = default) =>
        Task.FromResult(leagueCode != "tur.1" || matchId != "77" ? null : new MatchDetail(
            new Match("77", leagueCode, new DateTimeOffset(2026, 10, 9, 17, 0, 0, TimeSpan.Zero), MatchStatus.Live, "20'",
                new Team("432", "Galatasaray", "Galatasaray", null),
                new Team("436", "Fenerbahce", "Fenerbahce", null),
                new Score(1, 0)),
            [new MatchEvent(MatchEventType.PenaltyGoal, "12'", TeamSide.Home, "Icardi", null, PlayerId: "9")],
            [new MatchStat(MatchStatType.Possession, 61.5, 38.5)],
            new MatchLineups(Lineup("Icardi", "#fdb912"), Lineup("Dzeko", null)),
            new MatchInfo("RAMS Park", "Istanbul", null, "Halil Umut Meler", null),
            [new PreviousMeeting(
                "55", new DateTimeOffset(2026, 2, 22, 17, 0, 0, TimeSpan.Zero), "2025-26 Turkish Super Lig",
                new Team("436", "Fenerbahce", "Fenerbahce", null), new Team("432", "Galatasaray", "Galatasaray", null), new Score(0, 3))],
            Timeline: new MatchTimeline(
                TimelineSource.Commentary,
                [
                    new MatchAction(MatchActionType.ShotBlocked, TeamSide.Away, "8'", "501", "Dzeko", "9", 84.5, 40),
                    new MatchAction(MatchActionType.Corner, TeamSide.Away, "9'"),
                ],
                [])));

    private static TeamLineup Lineup(string striker, string? shirtColor) => new("4-4-2", shirtColor,
        [[Player("1", "Keeper", PlayerPosition.Goalkeeper, goals: 0)], [Player("9", striker, PlayerPosition.Forward, goals: 1)]],
        [Player("20", "Unused", position: null, goals: 0)]);

    private static LineupPlayer Player(string id, string name, PlayerPosition? position, int goals) =>
        new(id, name, name, Jersey: id, position, CameOnAt: null, WentOffAt: position == PlayerPosition.Forward ? "80'" : null,
            new PlayerMatchStats(goals, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));

    private static readonly Team Galatasaray = new("432", "Galatasaray", "Galatasaray", "https://logo.test/432.png");

    /// <summary>LaLiga before its first match, which is on.</summary>
    internal static readonly Match SpanishMatch = new(
        "90", "esp.1", new DateTimeOffset(2026, 10, 9, 17, 0, 0, TimeSpan.Zero), MatchStatus.Live, "20'",
        new Team("83", "Barcelona", "Barcelona", null), new Team("86", "Real Madrid", "Real Madrid", null), new Score(0, 1), Stage: "2026-27-laliga");

    private static readonly LeagueStandings SpanishTable = new("esp.1", "LALIGA",
    [
        new StandingsGroup("2026-27", [
            new StandingsRow(1, SpanishMatch.HomeTeam, 0, 0, 0, 0, 0, 0, 0, 0, "Champions League", "#81d6ac"),
            new StandingsRow(2, SpanishMatch.AwayTeam, 0, 0, 0, 0, 0, 0, 0, 0, null, null)]),
    ]);

    public Task<LeagueStandings?> GetStandingsAsync(string leagueCode, CancellationToken cancellationToken = default) =>
        Task.FromResult(leagueCode == "esp.1" ? SpanishTable : leagueCode != "tur.1" ? null : new LeagueStandings(leagueCode, "Turkish Super Lig",
        [
            new StandingsGroup("2026/2027", [new StandingsRow(1, Galatasaray, 6, 5, 1, 0, 14, 3, 11, 16, "Champions League", "#81d6ac")]),
        ]));

    public Task<LeagueLeaders?> GetLeagueLeadersAsync(string leagueCode, CancellationToken cancellationToken = default) =>
        Task.FromResult(leagueCode != "tur.1" ? null : new LeagueLeaders(
            leagueCode,
            "Turkish Super Lig",
            [new LeagueLeader("9", "Icardi", Galatasaray, PlayerPosition.Forward, 14, 15, 2, "https://img.test/icardi.png")],
            [new LeagueLeader("268478", "Gabriel Sara", Galatasaray, PlayerPosition.Midfielder, 16, 3, 7, "https://img.test/sara.png")]));

    public Task<LeagueTeams?> GetLeagueTeamsAsync(string leagueCode, CancellationToken cancellationToken = default) =>
        Task.FromResult(leagueCode != "tur.1" ? null : new LeagueTeams(leagueCode,
            [Galatasaray, new Team("1895", "Beşiktaş", "Beşiktaş", null)]));

    public Task<LeagueFixtures?> GetLeagueSeasonAsync(string leagueCode, DateOnly today, CancellationToken cancellationToken = default) =>
        leagueCode == "esp.1"
            ? Task.FromResult<LeagueFixtures?>(new LeagueFixtures(leagueCode, "LALIGA", [SpanishMatch]))
            : GetLeagueFixturesAsync(leagueCode, today, cancellationToken);

    public Task<LeagueFixtures?> GetLeagueFixturesAsync(string leagueCode, DateOnly from, CancellationToken cancellationToken = default) =>
        Task.FromResult(leagueCode != "tur.1" ? null : new LeagueFixtures(leagueCode, "Turkish Super Lig",
        [
            // Played already: not a fixture any more.
            new Match("80", leagueCode, new DateTimeOffset(2026, 10, 2, 17, 0, 0, TimeSpan.Zero), MatchStatus.Finished, "90'",
                Galatasaray, new Team("436", "Fenerbahce", "Fenerbahce", null), new Score(2, 1)),
            new Match("81", leagueCode, new DateTimeOffset(2026, 10, 16, 17, 0, 0, TimeSpan.Zero), MatchStatus.Scheduled, null,
                Galatasaray, new Team("1895", "Besiktas", "Besiktas", null), null, Venue: "RAMS Park",
                Odds: new MatchOdds(1.45m, 4.20m, 6.50m, "DraftKings")),
        ]));

    public Task<TeamProfile?> GetTeamProfileAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default) =>
        Task.FromResult(leagueCode != "tur.1" || teamId != "432" ? null : new TeamProfile(
            leagueCode, Galatasaray, IsNationalTeam: false, "1st in Turkish Super Lig", "RAMS Park", "Istanbul",
            [
                new Match("70", leagueCode, new DateTimeOffset(2026, 10, 2, 17, 0, 0, TimeSpan.Zero), MatchStatus.Finished, "90'",
                    Galatasaray, new Team("436", "Fenerbahce", "Fenerbahce", null), new Score(2, 1)),
            ],
            [
                new Match("71", "uefa.champions", new DateTimeOffset(2026, 10, 16, 17, 0, 0, TimeSpan.Zero), MatchStatus.Scheduled, null,
                    new Team("83", "Barcelona", "Barcelona", null), Galatasaray, null),
            ],
            [new League("tur.1", "Turkish Super Lig"), new League("uefa.champions", "UEFA Champions League")]));

    public Task<TeamExtras?> GetTeamExtrasAsync(TeamProfile team, CancellationToken cancellationToken = default) =>
        Task.FromResult<TeamExtras?>(null);

    public Task<PlayerProfile?> GetPlayerProfileAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default) =>
        Task.FromResult(playerId != "9" ? null : new PlayerProfile(
            "9", "Icardi", "9", PlayerPosition.Forward, "Argentina", "https://flag.test/arg.png", 33, 181, Galatasaray,
            [new PlayerCompetitionStats("2026-27 Turkish Super Lig", "tur.1", "Galatasaray", 5, 1, 4, 1, 14, 8, 1, 0, 3, 6, 2, null, null, null)]));

    public Task<Squad?> GetSquadAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default) =>
        Task.FromResult(leagueCode != "tur.1" || teamId != "432" ? null : new Squad(leagueCode, teamId, "Galatasaray",
        [
            new SquadPlayer("1", "Keeper", "1", PlayerPosition.Goalkeeper, 30, "Türkiye"),
            new SquadPlayer("9", "Icardi", "9", PlayerPosition.Forward, 33, "Argentina", "https://flags/arg.png", new SquadPlayerSeason(7, 5, 2)),
            new SquadPlayer("50", "Youngster", null, null, null, null),
        ]));

    public Task<Squad?> GetRosterAsync(string leagueCode, string teamId, CancellationToken cancellationToken = default) =>
        GetSquadAsync(leagueCode, teamId, cancellationToken);

    public Task<PlayerProfile?> GetPlayerSummaryAsync(string leagueCode, string playerId, CancellationToken cancellationToken = default) =>
        GetPlayerProfileAsync(leagueCode, playerId, cancellationToken);

    public Task<LeagueScoreboard> GetScoreboardAsync(string leagueCode, DateOnly date, CancellationToken cancellationToken = default)
    {
        Asked?.Invoke(leagueCode);
        return Task.FromResult(new LeagueScoreboard(new League(leagueCode, leagueCode), date, leagueCode != "tur.1" ? [] :
        [
            new Match($"stub-{date:yyyyMMdd}", leagueCode, new DateTimeOffset(date, new TimeOnly(17, 0), TimeSpan.Zero),
                MatchStatus.Finished, "FT",
                new Team("432", "Galatasaray", "Galatasaray", null),
                new Team("436", "Fenerbahce", "Fenerbahce", null),
                new Score(2, 1)),
        ]));
    }
}
