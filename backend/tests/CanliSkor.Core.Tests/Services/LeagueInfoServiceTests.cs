using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using CanliSkor.Core.Time;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static CanliSkor.Core.Tests.TestData;

namespace CanliSkor.Core.Tests.Services;

public class LeagueInfoServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 9, 18, 0, 0, TimeSpan.Zero);
    private static readonly Team Besiktas = new("1895", "Besiktas", "Besiktas", null);
    private static readonly LeagueStandings Table = new("tur.1", "Turkish Super Lig",
        [new StandingsGroup("2026/2027", [new StandingsRow(1, Besiktas, 6, 4, 0, 2, 14, 7, 7, 12, null, null)])]);
    private static readonly TeamProfile Profile = new("tur.1", Besiktas, false, "3rd in Turkish Super Lig", "Vodafone Park", "Istanbul", [], [], []);

    private static readonly PlayerProfile Striker = new("9", "Striker", "9", PlayerPosition.Forward, null, null, 28, 185, Besiktas, []);

    private readonly FakeFootballDataProvider _provider = new();
    private readonly FakeMatchStore _store = new();
    private readonly FakeTimeProvider _time = new(Now);

    private LeagueInfoService CreateService() => new(
        _provider,
        _store,
        new OnDemandFetchGate(),
        new ProviderMisses(_time),
        TestOptions.Leagues("tur.1", "eng.1"),
        _time,
        NullLogger<LeagueInfoService>.Instance);

    [Fact]
    public async Task Loads_standings_once_and_serves_them_from_the_cache()
    {
        _provider.Returns(Table);
        var service = CreateService();

        var first = await service.GetStandingsAsync("tur.1");
        _time.Advance(LeagueInfoService.StandingsRefreshAfter - TimeSpan.FromSeconds(1));
        var second = await service.GetStandingsAsync("tur.1");

        Assert.Same(Table, first?.Value);
        Assert.Equal(Now, first?.FetchedAtUtc);
        Assert.Same(first, second);
        Assert.Equal(["standings:tur.1"], _provider.InfoRequests);
    }

    [Fact]
    public async Task Player_is_loaded_once_whichever_followed_league_asks_for_it()
    {
        _provider.Returns(Striker);
        var service = CreateService();

        var first = await service.GetPlayerAsync("tur.1", "9");
        var second = await service.GetPlayerAsync("eng.1", "9");

        Assert.Same(Striker, first?.Value);
        Assert.Same(first, second);
        Assert.Equal(["player:tur.1:9"], _provider.InfoRequests);
    }

    [Fact]
    public async Task Whoever_can_be_found_is_and_a_day_later_the_club_is_asked_for_again()
    {
        _provider.Returns(Striker);
        var service = CreateService();
        (string, string)[] wanted = [("tur.1", "9"), ("eng.1", "9"), ("tur.1", "404"), ("mars.1", "9000")];

        Assert.Empty(await service.KnownPlayersAsync(["9"]));
        Assert.Same(Striker, Assert.Single(await service.FindPlayersAsync(wanted, TimeSpan.FromSeconds(5))).Value);
        Assert.Same(Striker, Assert.Single(await service.FindPlayersAsync([("eng.1", "9")], TimeSpan.FromSeconds(5))).Value);
        Assert.Same(Striker, Assert.Single(await service.KnownPlayersAsync(["9", "404"])).Value);
        Assert.Equal(["summary:tur.1:404", "summary:tur.1:9"], _provider.InfoRequests.Order(StringComparer.Ordinal));

        _provider.Returns(Striker with { Team = new Team("432", "Galatasaray", "GS", null) });
        _time.Advance(LeagueInfoService.RosterRefreshAfter);
        Assert.Equal("432", (await service.FindPlayersAsync([("tur.1", "9")], TimeSpan.FromSeconds(5)))["9"].Team!.Id);
    }

    [Fact]
    public async Task A_club_that_cannot_be_asked_for_stays_the_last_one_known()
    {
        _provider.Returns(Striker);
        var service = CreateService();
        await service.FindPlayersAsync([("tur.1", "9")], TimeSpan.FromSeconds(5));

        _provider.FailInfo = true;
        _time.Advance(LeagueInfoService.RosterRefreshAfter);

        Assert.Same(Striker, Assert.Single(await service.FindPlayersAsync([("tur.1", "9"), ("tur.1", "10")], TimeSpan.FromSeconds(5))).Value);
    }

    [Fact]
    public async Task Player_is_null_when_unknown_or_asked_for_under_a_league_that_is_not_followed()
    {
        _provider.Returns(Striker);
        var service = CreateService();

        Assert.Null(await service.GetPlayerAsync("tur.1", "404"));
        Assert.Null(await service.GetPlayerAsync("ger.1", "9"));
        Assert.Equal(["player:tur.1:404"], _provider.InfoRequests);
    }

    [Fact]
    public async Task Standings_are_refetched_once_they_are_old()
    {
        _provider.Returns(Table);
        var service = CreateService();
        await service.GetStandingsAsync("tur.1");

        _time.Advance(LeagueInfoService.StandingsRefreshAfter);
        var refreshed = await service.GetStandingsAsync("tur.1");

        Assert.Equal(2, _provider.InfoRequests.Count);
        Assert.Equal(_time.GetUtcNow(), refreshed?.FetchedAtUtc);
    }

    [Fact]
    public async Task Loads_a_team_and_caches_it_separately_from_the_standings()
    {
        _provider.Returns(Table);
        _provider.Returns(Profile);
        var service = CreateService();

        await service.GetStandingsAsync("tur.1");
        var team = await service.GetTeamAsync("tur.1", "1895");
        await service.GetTeamAsync("tur.1", "1895");

        Assert.Same(Profile, team?.Value);
        Assert.Equal(["standings:tur.1", "team:tur.1:1895", "extras:tur.1:1895"], _provider.InfoRequests.Distinct());
    }

    [Fact]
    public async Task An_id_nobody_knows_is_not_asked_for_again_with_every_visit()
    {
        var service = CreateService();
        for (var i = 0; i < 5; i++)
        {
            Assert.Null(await service.GetPlayerAsync("tur.1", "404"));
        }

        Assert.Single(_provider.InfoRequests);

        // But it may be known later.
        _provider.Returns(Striker with { Id = "404" });
        _time.Advance(ProviderMisses.UnknownFor);
        Assert.NotNull(await service.GetPlayerAsync("tur.1", "404"));
    }

    [Fact]
    public async Task While_the_provider_is_down_one_visitor_finds_out_for_all()
    {
        _provider.Returns(Table);
        var service = CreateService();
        await service.GetStandingsAsync("tur.1");
        _time.Advance(LeagueInfoService.StandingsRefreshAfter);
        _provider.InfoRequests.Clear();
        _provider.FailInfo = true;

        for (var i = 0; i < 5; i++)
        {
            Assert.NotNull(await service.GetStandingsAsync("tur.1"));
            await Assert.ThrowsAsync<FootballDataProviderException>(() => service.GetStandingsAsync("eng.1"));
        }

        Assert.Equal(["standings:tur.1", "standings:eng.1"], _provider.InfoRequests);

        _provider.FailInfo = false;
        _time.Advance(ProviderMisses.RetryFailedAfter);
        Assert.Equal(_time.GetUtcNow(), (await service.GetStandingsAsync("tur.1"))?.FetchedAtUtc);
    }

    [Fact]
    public async Task Unknown_team_and_league_without_data_are_null()
    {
        var service = CreateService();

        Assert.Null(await service.GetTeamAsync("tur.1", "404"));
        Assert.Null(await service.GetStandingsAsync("eng.1"));
    }

    [Fact]
    public async Task League_that_is_not_followed_never_reaches_the_provider()
    {
        var service = CreateService();

        Assert.Null(await service.GetStandingsAsync("ger.1"));
        Assert.Null(await service.GetTeamAsync("ger.1", "1895"));
        Assert.Empty(_provider.InfoRequests);
    }

    [Fact]
    public async Task Old_copy_is_served_when_the_provider_fails()
    {
        _provider.Returns(Table);
        var service = CreateService();
        var first = await service.GetStandingsAsync("tur.1");

        _time.Advance(LeagueInfoService.StandingsRefreshAfter);
        _provider.FailInfo = true;

        Assert.Same(first, await service.GetStandingsAsync("tur.1"));
    }

    [Fact]
    public async Task Provider_failure_with_nothing_cached_is_thrown()
    {
        _provider.FailInfo = true;

        await Assert.ThrowsAsync<FootballDataProviderException>(() => CreateService().GetTeamAsync("tur.1", "1895"));
    }

    [Fact]
    public async Task Leagues_take_their_names_from_todays_scoreboards()
    {
        var today = IstanbulTime.DateOf(Now);
        await _store.SetAsync(new ScoreboardSnapshot(new LeagueScoreboard(new League("tur.1", "Turkish Super Lig"), today, []), Now));

        var leagues = await CreateService().GetLeaguesAsync();

        // eng.1 hasn't been polled yet: its code stands in.
        Assert.Equal([new League("tur.1", "Turkish Super Lig"), new League("eng.1", "eng.1")], leagues);
    }

    [Fact]
    public async Task Fixtures_are_the_matches_still_to_play_soonest_first()
    {
        var team = new Team("2", "Other", "Other", null);
        Match At(string id, double hoursFromNow, MatchStatus status) =>
            new(id, "tur.1", Now.AddHours(hoursFromNow), status, null, Besiktas, team, null);
        _provider.Returns(new LeagueFixtures("tur.1", "Turkish Super Lig",
        [
            At("played", -48, MatchStatus.Finished),
            At("later", 72, MatchStatus.Scheduled),
            At("live", -1, MatchStatus.Live),
            At("postponed", 24, MatchStatus.Postponed),
            At("next", 26, MatchStatus.Scheduled),
        ]));

        var fixtures = await CreateService().GetFixturesAsync("tur.1");

        Assert.Equal(["live", "next", "later"], fixtures?.Value.Matches.Select(m => m.Id));
        Assert.Equal("Turkish Super Lig", fixtures?.Value.LeagueName);
        // Asked for from today's date in Istanbul (Now is 21:00 there on the 9th).
        Assert.Equal(["fixtures:tur.1:2026-10-09"], _provider.InfoRequests);
    }

    [Fact]
    public async Task Fixtures_are_cached_and_matches_that_have_been_played_since_drop_out()
    {
        var team = new Team("2", "Other", "Other", null);
        _provider.Returns(new LeagueFixtures("tur.1", "Turkish Super Lig",
        [
            new Match("soon", "tur.1", Now.AddHours(1), MatchStatus.Scheduled, null, Besiktas, team, null),
            new Match("tomorrow", "tur.1", Now.AddHours(24), MatchStatus.Scheduled, null, Besiktas, team, null),
        ]));
        var service = CreateService();
        await service.GetFixturesAsync("tur.1");

        // Five hours on (the cache is refreshed, the fake still says "Scheduled"): kickoff is long past.
        _time.Advance(TimeSpan.FromHours(5));
        var later = await service.GetFixturesAsync("tur.1");

        Assert.Equal(["tomorrow"], later?.Value.Matches.Select(m => m.Id));
    }

    [Fact]
    public async Task Season_keeps_played_matches_and_shows_todays_as_the_live_scoreboard_has_them()
    {
        var team = new Team("2", "Other", "Other", null);
        var today = IstanbulTime.Today(_time);
        Match At(string id, int hoursFromNow, MatchStatus status, Score? score = null) =>
            new(id, "tur.1", Now.AddHours(hoursFromNow), status, null, Besiktas, team, score);
        _provider.Returns(new LeagueFixtures("tur.1", "Turkish Super Lig",
            [At("played", -48, MatchStatus.Finished, new Score(2, 1)), At("now", -1, MatchStatus.Scheduled), At("next", 26, MatchStatus.Scheduled)]));
        await _store.SetAsync(new ScoreboardSnapshot(
            new LeagueScoreboard(new League("tur.1", "Turkish Super Lig"), today, [At("now", -1, MatchStatus.Live, new Score(1, 0)) with { Clock = "52'" }]), Now));

        var season = await CreateService().GetSeasonAsync("tur.1");

        Assert.Equal(["played", "now", "next"], season?.Value.Matches.Select(m => m.Id));
        var now = season!.Value.Matches[1];
        Assert.Equal((MatchStatus.Live, new Score(1, 0), "52'"), (now.Status, now.Score, now.Clock));
        Assert.Equal(["season:tur.1:2026-10-09"], _provider.InfoRequests);
    }

    [Fact]
    public async Task Search_loads_each_leagues_teams_once_and_then_answers_from_the_cache()
    {
        _provider.Returns(new LeagueTeams("tur.1", [Besiktas, new Team("432", "Galatasaray", "Galatasaray", null)]));
        _provider.Returns(new LeagueTeams("eng.1", [new Team("360", "Manchester United", "Man United", null)]));
        var service = CreateService();

        var first = await service.SearchTeamsAsync("gala");
        var second = await service.SearchTeamsAsync("united");

        Assert.Equal("Galatasaray", Assert.Single(first).Team.Name);
        Assert.Equal("eng.1", Assert.Single(second).League.Code);
        Assert.Equal(["teams:tur.1", "teams:eng.1"], _provider.InfoRequests);
    }

    [Fact]
    public async Task Search_leaves_out_a_league_that_cannot_be_loaded()
    {
        _provider.Returns(new LeagueTeams("eng.1", [new Team("360", "Manchester United", "Man United", null)]));
        _provider.FailTeamsOf.Add("tur.1");

        var results = await CreateService().SearchTeamsAsync("man");

        Assert.Equal("Manchester United", Assert.Single(results).Team.Name);
    }

    [Fact]
    public async Task Search_with_a_query_too_short_never_reaches_the_provider()
    {
        Assert.Empty(await CreateService().SearchTeamsAsync("g"));
        Assert.Empty(_provider.InfoRequests);
    }

    [Fact]
    public async Task Leaders_are_loaded_once_and_cached()
    {
        var leaders = new LeagueLeaders(
            "tur.1",
            "Turkish Super Lig",
            [new LeagueLeader("9", "Icardi", Besiktas, PlayerPosition.Forward, 14, 15, 2)],
            [new LeagueLeader("10", "Playmaker", Besiktas, PlayerPosition.Midfielder, 15, 3, 7)]);
        _provider.Returns(leaders);
        var service = CreateService();

        var first = await service.GetLeadersAsync("tur.1");
        _time.Advance(LeagueInfoService.LeadersRefreshAfter - TimeSpan.FromSeconds(1));
        var second = await service.GetLeadersAsync("tur.1");

        Assert.Same(leaders, first?.Value);
        Assert.Same(first, second);
        Assert.Equal(["leaders:tur.1"], _provider.InfoRequests);
    }

    [Fact]
    public async Task Leaders_ignore_unfollowed_leagues_and_serve_stale_cache_on_error()
    {
        var leaders = new LeagueLeaders("tur.1", "Turkish Super Lig", [], []);
        _provider.Returns(leaders);
        var service = CreateService();

        Assert.Null(await service.GetLeadersAsync("ger.1"));
        Assert.Empty(_provider.InfoRequests);

        var first = await service.GetLeadersAsync("tur.1");
        _time.Advance(LeagueInfoService.LeadersRefreshAfter);
        _provider.FailInfo = true;

        Assert.Same(first, await service.GetLeadersAsync("tur.1"));
    }
}
