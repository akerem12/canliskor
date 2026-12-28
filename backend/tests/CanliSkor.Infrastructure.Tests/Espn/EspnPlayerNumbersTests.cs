using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Espn;
using CanliSkor.Infrastructure.Portraits;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Infrastructure.Tests.Espn;

public sealed class EspnPlayerNumbersTests : IDisposable
{
    private const string Core = "http://sports.core.api.espn.com/v2/sports/soccer";
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);
    private static readonly Team Galatasaray = new("432", "Galatasaray", "Galatasaray", null);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly Source _source = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly EspnPlayerNumbers _numbers;

    public EspnPlayerNumbersTests() => _numbers = new EspnPlayerNumbers(
        _source, new PlayerPortraitService(_source, _cache, new NoPortraits(), NullLogger<PlayerPortraitService>.Instance), _time);

    public void Dispose()
    {
        _numbers.Dispose();
        _source.Dispose();
        _cache.Dispose();
    }

    private static string Stats(params (string Name, double Value)[] stats) =>
        $$$"""{"splits":{"id":"0","categories":[{"name":"any","stats":[{{{string.Join(",", stats.Select(s => $$$"""{"name":"{{{s.Name}}}","value":{{{s.Value.ToString(CultureInfo.InvariantCulture)}}} }"""))}}}]}]}}""";

    private static PlayerNumbers? Map(params (string, double)[] stats)
    {
        using var json = JsonDocument.Parse(Stats(stats));
        return EspnPlayerNumbersMapper.MapNumbers(json.RootElement);
    }

    private static Match Match(string id, double hoursAgo) => new(
        id, "tur.1", Now.AddHours(-hoursAgo), MatchStatus.Finished, null, Galatasaray, new Team("436", "Fenerbahce", "Fenerbahce", null), new Score(1, 0));

    [Fact]
    public void In_the_super_lig_the_zeros_of_what_is_not_counted_are_not_taken_for_numbers()
    {
        var numbers = Map(("appearances", 15), ("starts", 14), ("minutes", 1155), ("totalGoals", 10), ("goalAssists", 5), ("totalShots", 64), ("shotsOnTarget", 29),
            ("totalTackles", 10), ("totalPasses", 589), ("accuratePasses", 489), ("touches", 0), ("duels", 0), ("shotAssists", 0), ("interceptions", 0), ("recoveries", 0));

        Assert.Equal(new PlayerNumbers(15, 14, 1155, Goals: 10, Assists: 5, Shots: 64, ShotsOnTarget: 29, Tackles: 10, Passes: 589, AccuratePasses: 489), numbers);
    }

    [Fact]
    public void Where_every_touch_is_counted_a_zero_is_a_zero()
    {
        var numbers = Map(("appearances", 1), ("minutes", 90), ("totalPasses", 30), ("touches", 45), ("duels", 7), ("duelsWon", 3), ("shotAssists", 0), ("interceptions", 1))!;

        Assert.Equal((0, 1, 7, 3), (numbers.KeyPasses, numbers.Interceptions, numbers.Duels, numbers.DuelsWon));
        // Not in the answer at all.
        Assert.Null(numbers.Recoveries);
    }

    [Fact]
    public void Fewer_touches_than_passes_were_not_counted_all_the_time()
    {
        // Argentina, 2026.
        var numbers = Map(("appearances", 16), ("minutes", 1419), ("totalPasses", 325), ("touches", 181), ("shotAssists", 26))!;

        Assert.Equal(325, numbers.Passes);
        Assert.Null(numbers.KeyPasses);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"splits":{"categories":"none"}}""")]
    [InlineData("""{"splits":{"categories":[{"stats":[{"name":"appearances","value":0},{"name":"minutes","value":90}]}]}}""")]
    public void Without_an_appearance_there_are_no_numbers(string body)
    {
        using var json = JsonDocument.Parse(body);
        Assert.Null(EspnPlayerNumbersMapper.MapNumbers(json.RootElement));
    }

    private static string Season(string league, int year, params (string Type, int Stage, string Team)[] statistics) =>
        $$$"""
        {"season":{"$ref":"{{{Core}}}/leagues/{{{league}}}/seasons/{{{year}}}?lang=en"},"statistics":[{{{string.Join(",", statistics.Select(s =>
            $$$"""{"type":"{{{s.Type}}}","team":{"$ref":"{{{Core}}}/leagues/{{{league}}}/seasons/{{{year}}}/teams/{{{s.Team}}}?lang=en"},"statistics":{"$ref":"{{{Core}}}/leagues/{{{league}}}/seasons/{{{year}}}/types/{{{s.Stage}}}/{{{(s.Type == "team" ? $"teams/{s.Team}/" : "")}}}athletes/9/statistics/1?lang=en"}}"""))}}}]}
        """;

    private static string EventLog(int pages, params (string Match, string Team, bool Played)[] matches) =>
        $$$"""
        {"events":{"pageCount":{{{pages}}},"items":[{{{string.Join(",", matches.Select(m =>
            $$$"""{"event":{"$ref":"{{{Core}}}/leagues/arg.1/events/{{{m.Match}}}?lang=en"},"teamId":"{{{m.Team}}}","played":{{{(m.Played ? "true" : "false")}}}}"""))}}}]}}
        """;

    [Fact]
    public async Task A_season_is_the_latest_one_of_this_league_with_all_its_stages_and_clubs()
    {
        _source.Answers["athletes/9/statisticslog"] = $$"""
            {"entries":[
                {{Season("arg.1", 2025, ("team", 1, "11"))}},
                {{Season("arg.1.promotion", 2027, ("team", 1, "11"))}},
                {{Season("arg.1", 2026, ("total", 1, "11"), ("team", 1, "11"))}},
                {{Season("arg.1", 2026, ("total", 1, "12"), ("team", 1, "12"))}},
                {{Season("arg.1", 2026, ("total", 6, "11"), ("team", 6, "11"), ("team", 6, "11"))}}]}
            """;
        // ESPN's total is that of one club only.
        _source.Answers["leagues/arg.1/seasons/2026/types/1/athletes/9/statistics/0?lang=en"] = Stats(("appearances", 16), ("minutes", 1419), ("totalGoals", 9));
        _source.Answers["leagues/arg.1/seasons/2026/types/1/teams/11/athletes/9/statistics/0?lang=en"] = Stats(("appearances", 16), ("starts", 16), ("minutes", 1419), ("totalGoals", 9));
        _source.Answers["leagues/arg.1/seasons/2026/types/1/teams/12/athletes/9/statistics/0?lang=en"] = Stats(("appearances", 2), ("minutes", 20));
        _source.Answers["leagues/arg.1/seasons/2026/types/6/teams/11/athletes/9/statistics/0?lang=en"] = Stats(("appearances", 6), ("starts", 6), ("minutes", 538), ("totalGoals", 1));
        _source.Answers["leagues/arg.1/seasons/2026/athletes/9/eventlog?limit=100"] = EventLog(2, ("1", "11", true), ("2", "11", false));
        _source.Answers["leagues/arg.1/seasons/2026/athletes/9/eventlog?limit=100&page=2"] = EventLog(2, ("3", "12", true));

        var season = (await _numbers.GetSeasonAsync("arg.1", "9"))!;

        Assert.Equal(new PlayerNumbers(24, 22, 1977, Goals: 10), season.Total);
        Assert.Equal([("1", "11"), ("3", "12")], season.Matches);
        Assert.Equal(6, _source.Asked.Count);
    }

    [Fact]
    public async Task A_player_without_a_season_in_the_league_has_none()
    {
        _source.Answers["athletes/9/statisticslog"] = $$"""{"entries":[{{Season("eng.1", 2026, ("team", 1, "11"))}}]}""";

        Assert.Null(await _numbers.GetSeasonAsync("arg.1", "9"));
        Assert.Null(await _numbers.GetSeasonAsync("arg.1", "404"));
    }

    [Fact]
    public async Task A_match_long_over_is_asked_for_once_and_one_just_over_again()
    {
        foreach (var id in new[] { "1", "2" })
        {
            _source.Answers[$"leagues/tur.1/events/{id}/competitions/{id}/competitors/432/roster/9/statistics/0"] = Stats(("appearances", 1), ("starts", 1), ("minutes", 90));
        }

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(new PlayerNumbers(1, 1, 90), await _numbers.GetMatchAsync(Match("1", hoursAgo: 48), "432", "9"));
            Assert.Equal(new PlayerNumbers(1, 1, 90), await _numbers.GetMatchAsync(Match("2", hoursAgo: 2), "432", "9"));
            // On the bench: that is remembered as well.
            Assert.Null(await _numbers.GetMatchAsync(Match("3", hoursAgo: 48), "432", "9"));
        }

        Assert.Equal([1, 2, 1], new[] { "1", "2", "3" }.Select(id => _source.Asked.Count(path => path.Contains($"/events/{id}/", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task One_hiccup_does_no_harm_but_a_source_that_is_down_is_a_failure()
    {
        _source.Answers["leagues/tur.1/events/1/competitions/1/competitors/432/roster/9/statistics/0"] = Stats(("appearances", 1), ("minutes", 90));
        _source.Failures = 1;
        Assert.NotNull(await _numbers.GetMatchAsync(Match("1", hoursAgo: 48), "432", "9"));

        _source.Failures = 2;
        await Assert.ThrowsAsync<FootballDataProviderException>(() => _numbers.GetMatchAsync(Match("2", hoursAgo: 48), "432", "9"));
    }

    private static string Leader(string id, int value, string display, string team = "432") => $$$"""
        {"displayValue":"{{{display}}}","value":{{{value}}},"athlete":{"$ref":"{{{Core}}}/athletes/{{{id}}}"},"team":{"$ref":"{{{Core}}}/teams/{{{team}}}"},"statistics":{"$ref":"{{{Core}}}/stats/{{{id}}}"}}
        """;

    private void League(int limit, string first, string second, string firstList, string secondList)
    {
        _source.Answers["leagues/tur.1"] = $$$$"""{"displayName":"Süper Lig","season":{"leaders":{"$ref":"{{{{Core}}}}/leaders?lang=en"}}}""";
        _source.Answers[$"leaders?lang=en&limit={limit}"] = $$"""{"categories":[{"name":"{{first}}","leaders":[{{firstList}}]},{"name":"{{second}}","leaders":[{{secondList}}]}]}""";
        foreach (var id in Enumerable.Range(1, 20))
        {
            _source.Answers[$"athletes/{id}"] = $$$"""{"displayName":"Player {{{id}}}","position":{"abbreviation":"F"}}""";
        }
    }

    [Fact]
    public async Task Boards_per_90_minutes_leave_out_who_played_too_little()
    {
        League(100, "goalsLeaders", "assistsLeaders",
            string.Join(",", Leader("1", 10, "Matches: 17, Goals: 10"), Leader("2", 8, "Matches: 6, Goals: 8"), Leader("3", 7, "Matches: 10, Goals: 7")),
            Leader("1", 3, "Matches: 17, Assists: 3"));
        _source.Answers["stats/1"] = Stats(("appearances", 17), ("minutes", 1500));
        _source.Answers["stats/2"] = Stats(("appearances", 6), ("minutes", 500));
        _source.Answers["stats/3"] = Stats(("appearances", 10), ("minutes", 600));

        var boards = (await _numbers.GetBoardsAsync("tur.1", BoardGroup.Rates, [Galatasaray]))!.Boards;

        Assert.Equal([BoardKind.GoalsPer90, BoardKind.AssistsPer90], boards.Select(board => board.Kind));
        // 17 matches so far: a third of them is 510 minutes.
        Assert.All(boards, board => Assert.Equal(510, board.MinMinutes));
        Assert.Equal(
            [new BoardEntry("3", "Player 3", Galatasaray, PlayerPosition.Forward, 1.05, 7, 600), new BoardEntry("1", "Player 1", Galatasaray, PlayerPosition.Forward, 0.6, 10, 1500)],
            boards[0].Entries);
        Assert.Equal(0.18, boards[1].Entries.Single().Value);
        // The minutes and the name of somebody on both boards are asked for once.
        Assert.Single(_source.Asked, "stats/1");
        Assert.Single(_source.Asked, "athletes/1");
    }

    [Fact]
    public async Task Goals_for_a_former_club_are_not_divided_by_the_minutes_for_the_present_one()
    {
        League(100, "goalsLeaders", "assistsLeaders",
            string.Join(",", Leader("1", 9, "Matches: 16, Goals: 9"), Leader("2", 5, "Matches: 10, Goals: 5")), "");
        _source.Answers["stats/1"] = Stats(("appearances", 6), ("minutes", 500));
        // A match has been added there already.
        _source.Answers["stats/2"] = Stats(("appearances", 11), ("minutes", 900));

        var boards = (await _numbers.GetBoardsAsync("tur.1", BoardGroup.Rates, [Galatasaray]))!.Boards;

        Assert.Equal(("2", 0.5), (boards[0].Entries.Single().PlayerId, boards[0].Entries.Single().Value));
    }

    [Fact]
    public async Task Other_boards_need_no_minutes()
    {
        League(15, "shotsOnTarget", "totalShots",
            string.Join(",", Enumerable.Range(1, 12).Select(i => Leader($"{i}", 30 - i, $"{30 - i}"))),
            string.Join(",", Leader("1", 64, "64"), Leader("13", 60, "60", team: "999"), Leader("2", 0, "0")));

        var boards = (await _numbers.GetBoardsAsync("tur.1", BoardGroup.Shooting, [Galatasaray]))!.Boards;

        Assert.Equal(Enumerable.Range(1, 10).Select(i => $"{i}"), boards[0].Entries.Select(entry => entry.PlayerId));
        Assert.Equal(new BoardEntry("1", "Player 1", Galatasaray, PlayerPosition.Forward, 64), boards[1].Entries.Single());
        Assert.All(boards, board => Assert.Null(board.MinMinutes));
        Assert.DoesNotContain(_source.Asked, path => path.StartsWith("stats/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_league_without_leaders_has_empty_boards_and_an_unknown_one_none()
    {
        _source.Answers["leagues/fifa.friendly"] = """{"displayName":"Friendlies","season":{}}""";

        Assert.All((await _numbers.GetBoardsAsync("fifa.friendly", BoardGroup.Play, []))!.Boards, board => Assert.Empty(board.Entries));
        Assert.Null(await _numbers.GetBoardsAsync("xyz.1", BoardGroup.Play, []));
    }

    private sealed class NoPortraits : IOptionsMonitor<PortraitOptions>
    {
        public PortraitOptions CurrentValue { get; } = new() { Enabled = false };
        public PortraitOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<PortraitOptions, string?> listener) => null;
    }

    /// <summary>Answers by the part of the address after ".../soccer/"; anything else isn't there.</summary>
    private sealed class Source : HttpMessageHandler, IHttpClientFactory
    {
        private const string Root = "https://sports.core.api.espn.com/v2/sports/soccer/";

        public ConcurrentDictionary<string, string> Answers { get; } = new();

        public ConcurrentBag<string> Asked { get; } = [];

        /// <summary>So many requests go wrong from now on.</summary>
        public int Failures { get; set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri(Root) };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Failures > 0)
            {
                Failures--;
                throw new HttpRequestException("down");
            }

            var path = request.RequestUri!.AbsoluteUri[Root.Length..];
            Asked.Add(path);
            return Task.FromResult(Answers.TryGetValue(path, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
