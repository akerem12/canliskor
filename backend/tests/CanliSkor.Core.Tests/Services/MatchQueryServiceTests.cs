using CanliSkor.Core.Domain;
using CanliSkor.Core.Polling;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static CanliSkor.Core.Tests.TestData;

namespace CanliSkor.Core.Tests.Services;

public class MatchQueryServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 9, 18, 0, 0, TimeSpan.Zero); // 21:00 Istanbul
    private static readonly DateOnly Today = new(2026, 10, 9);

    private readonly FakeMatchStore _store = new();
    private readonly FakeFootballDataProvider _provider = new();
    private readonly PollSchedule _schedule = new();

    private MatchQueryService CreateService()
    {
        var time = new FakeTimeProvider(Now);
        var loader = new OnDemandScoreboardLoader(_provider, _store, new OnDemandFetchGate(), new ProviderMisses(time), time, NullLogger<OnDemandScoreboardLoader>.Instance);
        return new(_store, loader, _schedule, TestOptions.Leagues("tur.1", "eng.1", "esp.1"), time);
    }

    private Task Store(LeagueScoreboard scoreboard) => _store.SetAsync(new ScoreboardSnapshot(scoreboard, Now));

    [Fact]
    public async Task Today_returns_leagues_in_configured_order_without_empty_ones()
    {
        await Store(Scoreboard("esp.1", Today, Match(MatchStatus.Scheduled, Now.AddHours(1), "esp.1")));
        await Store(Scoreboard("eng.1", Today)); // no matches today
        await Store(Scoreboard("tur.1", Today, Match(MatchStatus.Live, Now.AddMinutes(-20))));

        var result = await CreateService().GetDayAsync();

        Assert.Equal(["tur.1", "esp.1"], result.Scoreboards.Select(s => s.Scoreboard.League.Code));
        Assert.Equal(DayCompleteness.Complete, result.Completeness);
        Assert.Empty(result.MissingLeagues);
    }

    [Fact]
    public async Task A_day_without_matches_is_told_apart_from_one_that_is_still_loading()
    {
        var before = await CreateService().GetDayAsync();
        Assert.Empty(before.Scoreboards);
        Assert.Equal(DayCompleteness.Loading, before.Completeness);
        Assert.Equal(["tur.1", "eng.1", "esp.1"], before.MissingLeagues);

        await Store(Scoreboard("tur.1", Today));
        await Store(Scoreboard("eng.1", Today));
        var halfway = await CreateService().GetDayAsync();
        Assert.Equal(DayCompleteness.Loading, halfway.Completeness);
        Assert.Equal(["esp.1"], halfway.MissingLeagues);

        await Store(Scoreboard("esp.1", Today));
        var empty = await CreateService().GetDayAsync();
        Assert.Empty(empty.Scoreboards);
        Assert.Equal(DayCompleteness.Complete, empty.Completeness);
    }

    [Fact]
    public async Task A_league_that_was_asked_for_in_vain_does_not_keep_the_day_loading_for_good()
    {
        await Store(Scoreboard("tur.1", Today, Match(MatchStatus.Live, Now.AddMinutes(-20))));
        await Store(Scoreboard("eng.1", Today));
        _schedule.Set("esp.1", Today, Now.AddMinutes(1));

        var result = await CreateService().GetDayAsync();

        Assert.Equal(DayCompleteness.Partial, result.Completeness);
        Assert.Equal(["esp.1"], result.MissingLeagues);
        Assert.Single(result.Scoreboards);
    }

    [Fact]
    public async Task The_version_says_whether_anything_is_different()
    {
        await Store(Scoreboard("tur.1", Today, Match(MatchStatus.Live, Now.AddMinutes(-20))));
        var service = CreateService();
        var first = (await service.GetDayAsync()).Version;
        Assert.Equal(first, (await service.GetDayAsync()).Version);

        // Even a league without matches counts: it makes the day complete.
        await Store(Scoreboard("eng.1", Today));
        var second = (await service.GetDayAsync()).Version;
        Assert.NotEqual(first, second);

        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("eng.1", Today), Now.AddSeconds(5)));
        Assert.NotEqual(second, (await service.GetDayAsync()).Version);
    }

    [Fact]
    public async Task Live_returns_only_in_play_matches_including_yesterday()
    {
        var live = Match(MatchStatus.Live, Now.AddMinutes(-20));
        var halfTime = Match(MatchStatus.HalfTime, Now.AddMinutes(-50), "eng.1");
        var lateGame = Match(MatchStatus.Live, Now.AddHours(-3), "esp.1");
        await Store(Scoreboard("tur.1", Today, live, Match(MatchStatus.Finished, Now.AddHours(-3))));
        await Store(Scoreboard("eng.1", Today, halfTime));
        await Store(Scoreboard("esp.1", Today.AddDays(-1), lateGame));
        await Store(Scoreboard("esp.1", Today, Match(MatchStatus.Scheduled, Now.AddHours(1), "esp.1")));

        var result = await CreateService().GetLiveAsync();

        Assert.Equal([live, halfTime, lateGame], result.SelectMany(s => s.Scoreboard.Matches));
    }

    [Fact]
    public async Task Live_merges_yesterday_and_today_for_the_same_league_without_duplicates()
    {
        var lateGame = Match(MatchStatus.Live, Now.AddHours(-3), "tur.1");
        var todayGame = Match(MatchStatus.Live, Now.AddMinutes(-15), "tur.1");
        await Store(Scoreboard("tur.1", Today.AddDays(-1), lateGame));
        await Store(Scoreboard("tur.1", Today, lateGame, todayGame));

        var result = await CreateService().GetLiveAsync();

        var league = Assert.Single(result);
        Assert.Equal("tur.1", league.Scoreboard.League.Code);
        Assert.Equal([lateGame, todayGame], league.Scoreboard.Matches);
    }

    [Fact]
    public async Task Returns_empty_before_first_poll()
    {
        Assert.Empty((await CreateService().GetDayAsync()).Scoreboards);
        Assert.Empty(_provider.Requests); // today belongs to the poller, never loaded on demand
    }

    [Fact]
    public async Task Other_days_are_loaded_on_demand()
    {
        var lastSunday = Today.AddDays(-5);
        _provider.Returns(Scoreboard("tur.1", lastSunday, Match(MatchStatus.Finished, Now.AddDays(-5))));
        _provider.Returns(Scoreboard("eng.1", lastSunday));
        // esp.1 fails: the other leagues are still returned.

        var result = await CreateService().GetDayAsync(lastSunday);

        Assert.Equal(["tur.1"], result.Scoreboards.Select(s => s.Scoreboard.League.Code));
        Assert.Equal(DayCompleteness.Partial, result.Completeness);
        Assert.Equal(["esp.1"], result.MissingLeagues);
    }

    [Theory]
    [InlineData(-7, true)]
    [InlineData(7, true)]
    [InlineData(-8, false)]
    [InlineData(8, false)]
    public void Browsing_is_limited_to_a_week_around_today(int daysFromToday, bool browsable) =>
        Assert.Equal(browsable, CreateService().IsBrowsable(Today.AddDays(daysFromToday)));

    [Fact]
    public async Task Dates_out_of_range_are_rejected() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => CreateService().GetDayAsync(Today.AddDays(30)));
}
