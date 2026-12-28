using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Services;
using CanliSkor.Core.Time;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Core.Tests.Services;

public class MatchAnalysisServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);
    private static readonly Team Home = new("1", "Home", "Home", null);
    private static readonly Team Away = new("2", "Away", "Away", null);
    private static readonly Team Third = new("3", "Third", "Third", null);

    private readonly FakeFootballDataProvider _provider = new();
    private readonly FakeMatchStore _store = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly ObservedTimelines _observed;

    public MatchAnalysisServiceTests() => _observed = new ObservedTimelines(_time);

    private LeagueInfoService CreateLeagues() => new(
        _provider, _store, new OnDemandFetchGate(), new ProviderMisses(_time), TestOptions.Leagues("tur.1"), _time, NullLogger<LeagueInfoService>.Instance);

    private MatchAnalysisService CreateService() => new(
        new MatchDetailService(
            _provider, _store, new OnDemandFetchGate(), new ProviderMisses(_time), TestOptions.Leagues("tur.1"),
            new StaticOptionsMonitor<PollingOptions>(TestOptions.Polling()), _time, NullLogger<MatchDetailService>.Instance),
        CreateLeagues(), new MatchTimelines(_observed), new HalfAGoalEach());

    private static Match Match(string id, Team home, Team away, Score? score, double daysAgo, MatchStatus status = MatchStatus.Finished) =>
        new(id, "tur.1", Now.AddDays(-daysAgo), status, status.IsInPlay() ? "30'" : null, home, away, score, Stage: "season");

    private static StandingsRow Row(int rank, Team team, params Match[] matches)
    {
        var r = TeamRecord.Of(team.Id, matches);
        return new StandingsRow(rank, team, r.Played, r.Wins, r.Draws, r.Losses, r.GoalsFor, r.GoalsAgainst, r.GoalDifference, r.Points, null, null);
    }

    [Fact]
    public async Task A_timeline_from_the_provider_gets_its_expected_goals()
    {
        var shot = new MatchAction(MatchActionType.ShotOffTarget, TeamSide.Home, "3'", "9");
        _provider.Returns(new MatchDetail(Match("77", Home, Away, new Score(0, 0), 0, MatchStatus.Live), [], [], Timeline: new MatchTimeline(TimelineSource.Commentary, [shot], [])));

        var analysis = await CreateService().GetAsync("tur.1", "77");

        Assert.Equal([shot with { ExpectedGoals = 0.5 }], analysis!.Timeline!.Actions);
        Assert.Equal(Now, analysis.UpdatedUtc);
    }

    [Fact]
    public async Task Without_one_there_is_what_the_server_saw_itself()
    {
        var match = Match("77", Home, Away, new Score(0, 0), 0, MatchStatus.Live);
        _provider.Returns(new MatchDetail(match, [], []));
        var service = CreateService();
        Assert.Null((await service.GetAsync("tur.1", "77"))!.Timeline);

        _observed.Look(match with { Totals = MatchTotals.None with { HomePossession = 50 } });
        _observed.Look(match with { Clock = "31'", Totals = new MatchTotals(new TeamTotals(1, 0, 0), new TeamTotals(0, 0, 0)) });

        var timeline = (await service.GetAsync("tur.1", "77"))!.Timeline!;
        Assert.Equal(TimelineSource.Observed, timeline.Source);
        // Nobody to ask about a shot that has no id.
        Assert.Equal([new MatchAction(MatchActionType.OtherShot, TeamSide.Home, "31'")], timeline.Actions);
    }

    [Fact]
    public async Task An_unknown_match_or_league_has_no_analysis()
    {
        Assert.Null(await CreateService().GetAsync("tur.1", "404"));
        Assert.Null(await CreateService().GetAsync("ger.1", "77"));
        Assert.False((await CreateService().CompareAsync("tur.1", "404")).Found);
    }

    [Fact]
    public void Compares_the_season_before_the_match()
    {
        Match[] season =
        [
            Match("a", Home, Third, new Score(2, 0), 40),
            Match("b", Third, Home, new Score(1, 1), 30),
            Match("c", Home, Away, new Score(0, 3), 20),
            Match("d", Away, Third, new Score(0, 0), 15),
            Match("e", Third, Away, new Score(2, 1), 10),
            // The match itself, one after it, and one that was called off.
            Match("77", Home, Away, null, 0, MatchStatus.Scheduled),
            Match("f", Home, Third, new Score(9, 0), -5),
            Match("g", Third, Home, null, 5, MatchStatus.Postponed),
        ];
        var table = new LeagueStandings("tur.1", "Lig", [new StandingsGroup("2026", [Row(1, Third), Row(2, Away), Row(3, Home)])]);

        var comparison = MatchAnalysisService.Compare(season[5], season, table)!;

        Assert.Equal(3, comparison.Home.Rank);
        Assert.Equal(new TeamRecord(1, 1, 1, 3, 4), comparison.Home.All);
        Assert.Equal(new TeamRecord(1, 0, 1, 2, 3), comparison.Home.AtVenue);
        Assert.Equal((1, 1), (comparison.Home.CleanSheets, comparison.Home.Scoreless));
        Assert.Equal([MatchResult.Win, MatchResult.Draw, MatchResult.Loss], comparison.Home.Last);
        Assert.Equal(new TeamRecord(1, 0, 1, 4, 2), comparison.Away.AtVenue);
        Assert.Equal(2, comparison.Away.Rank);

        // Once it has started, the table may have moved on.
        Assert.Null(MatchAnalysisService.Compare(season[5] with { Status = MatchStatus.Live }, season, table)!.Home.Rank);
        // Two matches say nothing yet.
        Assert.Null(MatchAnalysisService.Compare(season[5], season[1..], table));
    }

    [Fact]
    public async Task A_competition_without_a_table_is_not_compared_and_its_season_not_loaded()
    {
        _provider.Returns(new MatchDetail(Match("77", Home, Away, null, -1, MatchStatus.Scheduled), [], []));
        _provider.Returns(new LeagueStandings("tur.1", "Friendlies", []));

        Assert.Equal((true, null), await CreateService().CompareAsync("tur.1", "77"));
        Assert.DoesNotContain(_provider.InfoRequests, request => request.StartsWith("season:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_live_table_asks_for_the_season_only_while_there_is_something_to_add()
    {
        Match[] earlier = [Match("a", Home, Third, new Score(2, 0), 40), Match("b", Away, Third, new Score(1, 0), 30)];
        var playing = Match("77", Home, Away, new Score(0, 1), 0, MatchStatus.Live);
        _provider.Returns(new LeagueStandings("tur.1", "Lig", [new StandingsGroup("2026", [Row(1, Home, earlier), Row(2, Away, earlier), Row(3, Third, earlier)])]));
        _provider.Returns(new LeagueFixtures("tur.1", "Lig", [.. earlier, playing with { Score = null, Status = MatchStatus.Scheduled }]));
        var leagues = CreateLeagues();

        Assert.Null(await leagues.GetLiveStandingsAsync("tur.1"));
        Assert.Empty(_provider.InfoRequests);

        await _store.SetAsync(new ScoreboardSnapshot(new LeagueScoreboard(new League("tur.1", "Lig"), IstanbulTime.Today(_time), [playing]), Now));
        var live = await leagues.GetLiveStandingsAsync("tur.1");

        Assert.Equal(["Away", "Home", "Third"], live!.Value.Groups.Single().Rows.Select(r => r.Row.Team.Name));
        Assert.Equal(Now, live.FetchedAtUtc);
        Assert.Null(await leagues.GetLiveStandingsAsync("ger.1"));
    }

    private sealed class HalfAGoalEach : IExpectedGoalsSource
    {
        public Task<MatchTimeline> AddAsync(Match match, MatchTimeline timeline, CancellationToken cancellationToken = default) =>
            Task.FromResult(timeline with { Actions = [.. timeline.Actions.Select(a => a with { ExpectedGoals = 0.5 })] });
    }
}
