using CanliSkor.Core.Domain;
using CanliSkor.Core.Polling;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static CanliSkor.Core.Tests.TestData;

namespace CanliSkor.Core.Tests.Services;

public class MatchFeedServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 9, 18, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 10, 9);
    private static readonly Team Galatasaray = new("432", "Galatasaray", "Galatasaray", null);
    private static readonly Team Fenerbahce = new("436", "Fenerbahce", "Fenerbahce", null);

    private readonly FakeFootballDataProvider _provider = new();
    private readonly FakeMatchStore _store = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly LeagueInfoService _leagues;
    private readonly MatchFeedService _feeds;

    public MatchFeedServiceTests()
    {
        var followed = TestOptions.Leagues("tur.1", "eng.1");
        _leagues = new LeagueInfoService(
            _provider, _store, new OnDemandFetchGate(), new ProviderMisses(_time), followed, _time, NullLogger<LeagueInfoService>.Instance);
        _feeds = new MatchFeedService(_leagues, _store, followed, _time);
    }

    [Fact]
    public async Task Every_match_is_there_once_and_in_order_whoever_it_came_with()
    {
        var derby = Match(MatchStatus.Scheduled, Now.AddDays(3)) with { Id = "3", Venue = "from the teams" };
        var played = Match(MatchStatus.Finished, Now.AddDays(-3)) with { Id = "1" };
        var other = Match(MatchStatus.Scheduled, Now.AddDays(1)) with { Id = "2" };
        _provider.Returns(Team(Galatasaray, [played], [derby]));
        _provider.Returns(Team(Fenerbahce, [], [derby]));
        _provider.Returns(new LeagueFixtures("tur.1", "Turkish Super Lig", [other, derby with { Venue = "from the league" }]));

        var feed = await _feeds.GetAsync([("tur.1", "432"), ("tur.1", "436")], ["tur.1"]);

        Assert.Equal(["1", "2", "3"], feed.Matches.Select(match => match.Id));
        Assert.Equal("from the league", feed.Matches[2].Venue);
        Assert.Equal([new League("tur.1", "Turkish Super Lig"), new League("uefa.champions", "Champions League")], feed.Competitions.OrderBy(l => l.Code));
        Assert.Empty(feed.MissingTeams);
        Assert.Empty(feed.MissingLeagues);
    }

    [Fact]
    public async Task What_cannot_be_loaded_is_named_and_costs_only_its_own_matches()
    {
        _provider.Returns(Team(Galatasaray, [], [Match(MatchStatus.Scheduled, Now.AddDays(3))]));

        var feed = await _feeds.GetAsync([("tur.1", "432"), ("tur.1", "999"), ("ger.1", "132")], ["tur.1", "xyz.9"]);

        Assert.Single(feed.Matches);
        Assert.Equal(["999", "132"], feed.MissingTeams);
        Assert.Equal(["tur.1", "xyz.9"], feed.MissingLeagues);
    }

    [Fact]
    public async Task A_source_that_is_down_leaves_an_empty_list_not_an_error()
    {
        _provider.FailInfo = true;

        var feed = await _feeds.GetAsync([("tur.1", "432")], ["tur.1"]);

        Assert.Empty(feed.Matches);
        Assert.Equal(["432"], feed.MissingTeams);
        Assert.Equal(["tur.1"], feed.MissingLeagues);
    }

    [Fact]
    public async Task A_match_in_play_has_the_score_of_the_scoreboard()
    {
        var match = Match(MatchStatus.Scheduled, Now.AddMinutes(-20)) with { Id = "7", LeagueCode = "tur.1" };
        _provider.Returns(Team(Galatasaray, [], [match]));
        await _store.SetAsync(new ScoreboardSnapshot(
            Scoreboard("tur.1", Today, match with { Status = MatchStatus.Live, Score = new Score(1, 0) }, Match(MatchStatus.Live, Now.AddMinutes(-20))), Now));

        var feed = await _feeds.GetAsync([("tur.1", "432")], []);

        Assert.Equal(new Score(1, 0), Assert.Single(feed.Matches).Score);
    }

    [Fact]
    public async Task It_asks_for_nothing_twice_and_for_no_extras()
    {
        _provider.Returns(Team(Galatasaray, [], []));
        _provider.Returns(new LeagueFixtures("tur.1", "Turkish Super Lig", []));

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => _feeds.GetAsync([("tur.1", "432"), ("tur.1", "432")], ["tur.1", "tur.1"])));
        Assert.Equal(["season:tur.1:2026-10-09", "team:tur.1:432"], _provider.InfoRequests.Order());

        // And the team's own page starts from what the list has loaded.
        _provider.Extras = new TeamExtras(new CoachInfo("Okan Buruk", 52, null, null, null), "€381.50M");
        var team = (await _leagues.GetTeamAsync("tur.1", "432"))!.Value;
        Assert.Equal(("Okan Buruk", "€381.50M"), (team.Coach?.Name, team.MarketValue));
        Assert.Equal(3, _provider.InfoRequests.Count);
    }

    private static TeamProfile Team(Team team, IReadOnlyList<Match> recent, IReadOnlyList<Match> upcoming) =>
        new("tur.1", team, false, null, null, null, recent, upcoming, [new League("tur.1", "Super Lig"), new League("uefa.champions", "Champions League")]);
}
