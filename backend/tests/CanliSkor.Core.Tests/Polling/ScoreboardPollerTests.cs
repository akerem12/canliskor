using System.Net;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Options;
using CanliSkor.Core.Polling;
using CanliSkor.Core.Services;
using CanliSkor.Core.Tests.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static CanliSkor.Core.Tests.TestData;

namespace CanliSkor.Core.Tests.Polling;

public class ScoreboardPollerTests
{
    // 22:30 UTC on 3 Oct is already 01:30 on 4 Oct in Istanbul (UTC+3).
    private static readonly DateTimeOffset Now = new(2026, 10, 3, 22, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 10, 4);
    private static readonly DateOnly Yesterday = new(2026, 10, 3);

    private readonly FakeFootballDataProvider _provider = new();
    private readonly FakeMatchStore _store = new();
    private readonly FakeMatchUpdatePublisher _publisher = new();
    private readonly FakeTimeProvider _time = new(Now);

    private readonly MatchViewerRegistry _viewers = new();
    private readonly PollSchedule _schedule = new();
    private readonly NotificationSignal _signal = new();
    private readonly ObservedTimelines _observed;

    public ScoreboardPollerTests() => _observed = new ObservedTimelines(_time);

    private ScoreboardPoller CreatePoller(params string[] leagues) => new(
        _provider,
        _store,
        _publisher,
        CreateRefresher(leagues),
        _schedule,
        _signal,
        _observed,
        TestOptions.Leagues(leagues),
        new StaticOptionsMonitor<PollingOptions>(TestOptions.Polling()),
        _time,
        NullLogger<ScoreboardPoller>.Instance);

    private LiveDetailRefresher CreateRefresher(params string[] leagues) => new(
        _viewers,
        new MatchDetailService(
            _provider,
            _store,
            new OnDemandFetchGate(),
            new ProviderMisses(_time),
            TestOptions.Leagues(leagues),
            new StaticOptionsMonitor<PollingOptions>(TestOptions.Polling()),
            _time,
            NullLogger<MatchDetailService>.Instance),
        new MatchCompletion(
            new FakeMatchDetailEnricher(),
            new MatchTimelines(_observed),
            new PlayerRatings(Microsoft.Extensions.Options.Options.Create(new PlayerRatingOptions { Own = true }), _time)),
        _publisher,
        _schedule,
        _time,
        NullLogger<LiveDetailRefresher>.Instance);

    [Fact]
    public async Task Fetches_every_league_for_today_in_istanbul_and_stores_it()
    {
        // Yesterday is known and over, so only today is fetched.
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("tur.1", Yesterday), Now.AddHours(-1)));
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("eng.1", Yesterday), Now.AddHours(-1)));
        _provider.Returns(Scoreboard("tur.1", Today));
        _provider.Returns(Scoreboard("eng.1", Today));

        await CreatePoller("tur.1", "eng.1").PollAsync(CancellationToken.None);

        Assert.Equal([("tur.1", Today), ("eng.1", Today)], _provider.Requests);
        var stored = await _store.GetAsync("tur.1", Today);
        Assert.NotNull(stored);
        Assert.Equal(Now, stored.FetchedAtUtc);
        Assert.NotNull(await _store.GetAsync("eng.1", Today));
    }

    [Fact]
    public async Task Returns_live_interval_when_a_match_is_live()
    {
        _provider.Returns(Scoreboard("tur.1", Today, Match(MatchStatus.Live, Now.AddMinutes(-20))));

        var delay = await CreatePoller("tur.1").PollAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(30), delay);
    }

    [Fact]
    public async Task What_the_scoreboard_counts_is_timed_with_every_poll()
    {
        var match = Match(MatchStatus.Live, Now.AddMinutes(-20)) with { Clock = "20'", Totals = MatchTotals.None with { HomePossession = 50 } };
        _provider.Returns(Scoreboard("tur.1", Today, match));
        var poller = CreatePoller("tur.1");
        _time.Advance(await poller.PollAsync(CancellationToken.None));

        _provider.Returns(Scoreboard("tur.1", Today, match with { Clock = "21'", Totals = new MatchTotals(new TeamTotals(1, 1, 0), new TeamTotals(0, 0, 0)) }));
        await poller.PollAsync(CancellationToken.None);

        Assert.Equal([new MatchAction(MatchActionType.ShotOnTarget, TeamSide.Home, "21'")], _observed.Of(match.LeagueCode, match.Id)?.Actions);
    }

    [Fact]
    public async Task Only_leagues_with_a_match_in_play_are_polled_at_the_live_interval()
    {
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("tur.1", Yesterday), Now.AddHours(-1)));
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("eng.1", Yesterday), Now.AddHours(-1)));
        _provider.Returns(Scoreboard("tur.1", Today, Match(MatchStatus.Live, Now.AddMinutes(-20))));
        _provider.Returns(Scoreboard("eng.1", Today, Match(MatchStatus.Finished, Now.AddHours(-3))));
        var poller = CreatePoller("tur.1", "eng.1");

        var delay = await poller.PollAsync(CancellationToken.None);
        _time.Advance(delay);
        await poller.PollAsync(CancellationToken.None);

        Assert.Equal([("tur.1", Today), ("eng.1", Today), ("tur.1", Today)], _provider.Requests);
    }

    [Fact]
    public async Task A_quiet_league_is_polled_again_after_the_idle_interval()
    {
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("eng.1", Yesterday), Now.AddHours(-1)));
        _provider.Returns(Scoreboard("eng.1", Today, Match(MatchStatus.Finished, Now.AddHours(-3))));
        var poller = CreatePoller("eng.1");

        Assert.Equal(TimeSpan.FromMinutes(15), await poller.PollAsync(CancellationToken.None));
        _time.Advance(TimeSpan.FromMinutes(14));
        await poller.PollAsync(CancellationToken.None);
        Assert.Single(_provider.Requests);

        _time.Advance(TimeSpan.FromMinutes(1));
        await poller.PollAsync(CancellationToken.None);
        Assert.Equal(2, _provider.Requests.Count);
    }

    [Fact]
    public async Task A_league_about_to_kick_off_is_polled_at_the_live_interval()
    {
        // Lead time in the tests: 2 minutes.
        _provider.Returns(Scoreboard("tur.1", Today, Match(MatchStatus.Scheduled, Now.AddSeconds(90))));

        Assert.Equal(TimeSpan.FromSeconds(30), await CreatePoller("tur.1").PollAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_failing_league_is_not_asked_again_before_the_retry_interval()
    {
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("tur.1", Yesterday), Now.AddHours(-1)));
        // _provider has no data configured, so every fetch fails.
        var poller = CreatePoller("tur.1");

        await poller.PollAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromSeconds(30));
        await poller.PollAsync(CancellationToken.None);
        Assert.Single(_provider.Requests);

        _time.Advance(TimeSpan.FromSeconds(30));
        await poller.PollAsync(CancellationToken.None);
        Assert.Equal(2, _provider.Requests.Count);
    }

    [Fact]
    public async Task Provider_failure_keeps_last_snapshot_and_retries_sooner()
    {
        var previous = new ScoreboardSnapshot(Scoreboard("tur.1", Today, Match(MatchStatus.Finished, Now.AddHours(-3))), Now.AddMinutes(-15));
        await _store.SetAsync(previous);
        // _provider has no data configured, so every fetch fails.

        var delay = await CreatePoller("tur.1").PollAsync(CancellationToken.None);

        Assert.Same(previous, await _store.GetAsync("tur.1", Today));
        Assert.Equal(TimeSpan.FromMinutes(1), delay); // ErrorRetryInterval instead of 15 min idle
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, 30)]
    [InlineData(HttpStatusCode.Forbidden, 60)]
    [InlineData(HttpStatusCode.TooManyRequests, 60)]
    public async Task A_league_in_play_is_asked_again_at_once_unless_the_provider_turned_us_away(HttpStatusCode status, int seconds)
    {
        var playing = new ScoreboardSnapshot(Scoreboard("tur.1", Today, Match(MatchStatus.Live, Now.AddMinutes(-30))), Now.AddSeconds(-5));
        await _store.SetAsync(playing);
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("tur.1", Yesterday), Now.AddHours(-1)));
        // _provider has no data configured, so every fetch fails.
        _provider.Reason = new HttpRequestException("no", null, status);
        var poller = CreatePoller("tur.1");

        Assert.Equal(TimeSpan.FromSeconds(seconds), await poller.PollAsync(CancellationToken.None));
        Assert.Same(playing, await _store.GetAsync("tur.1", Today));

        _provider.Returns(Scoreboard("tur.1", Today, Match(MatchStatus.Live, Now.AddMinutes(-30), score: new Score(1, 0))));
        _time.Advance(TimeSpan.FromSeconds(seconds));
        await poller.PollAsync(CancellationToken.None);

        Assert.Equal(new Score(1, 0), (await _store.GetAsync("tur.1", Today))!.Scoreboard.Matches[0].Score);
    }

    [Fact]
    public async Task One_failing_league_does_not_block_the_others()
    {
        _provider.Returns(Scoreboard("eng.1", Today));

        await CreatePoller("tur.1", "eng.1").PollAsync(CancellationToken.None);

        Assert.NotNull(await _store.GetAsync("eng.1", Today));
    }

    [Fact]
    public async Task Keeps_polling_yesterday_while_a_match_there_is_still_live()
    {
        // Kicked off 22:00 Istanbul yesterday, now 01:30 — e.g. extra time and penalties.
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("uefa.champions", Yesterday, Match(MatchStatus.Live, Now.AddMinutes(-150))), Now.AddSeconds(-30)));
        _provider.Returns(Scoreboard("uefa.champions", Yesterday, Match(MatchStatus.Finished, Now.AddMinutes(-150))));
        _provider.Returns(Scoreboard("uefa.champions", Today));

        await CreatePoller("uefa.champions").PollAsync(CancellationToken.None);

        Assert.Equal([("uefa.champions", Today), ("uefa.champions", Yesterday)], _provider.Requests);
        var updated = await _store.GetAsync("uefa.champions", Yesterday);
        Assert.Equal(MatchStatus.Finished, Assert.Single(updated!.Scoreboard.Matches).Status);
    }

    [Fact]
    public async Task Publishes_changes_compared_to_the_previous_snapshot()
    {
        var match = Match(MatchStatus.Live, Now.AddMinutes(-20), score: new Score(0, 0));
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("tur.1", Today, match), Now.AddSeconds(-30)));
        _provider.Returns(Scoreboard("tur.1", Today, match with { Score = new Score(1, 0) }));

        await CreatePoller("tur.1").PollAsync(CancellationToken.None);

        var change = Assert.Single(_publisher.Published);
        Assert.Equal(MatchChangeKind.Score, change.Kinds);
        Assert.Equal(new Score(1, 0), change.Match.Score);
    }

    [Fact]
    public async Task A_change_wakes_the_notifier_and_no_change_does_not()
    {
        var match = Match(MatchStatus.Live, Now.AddMinutes(-20), score: new Score(0, 0));
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("tur.1", Today, match), Now.AddSeconds(-30)));
        _provider.Returns(Scoreboard("tur.1", Today, match));
        var waiting = _signal.WaitAsync(TimeSpan.FromHours(1), _time, CancellationToken.None);

        await CreatePoller("tur.1").PollAsync(CancellationToken.None);
        Assert.False(waiting.IsCompleted);

        _provider.Returns(Scoreboard("tur.1", Today, match with { Status = MatchStatus.HalfTime }));
        _time.Advance(TimeSpan.FromMinutes(1));
        await CreatePoller("tur.1").PollAsync(CancellationToken.None);
        await waiting.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.True(waiting.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task First_poll_publishes_nothing()
    {
        _provider.Returns(Scoreboard("tur.1", Today, Match(MatchStatus.Live, Now.AddMinutes(-20))));

        await CreatePoller("tur.1").PollAsync(CancellationToken.None);

        Assert.Empty(_publisher.Published);
    }

    [Fact]
    public async Task Publish_failure_does_not_fail_the_poll()
    {
        var match = Match(MatchStatus.Live, Now.AddMinutes(-20), score: new Score(0, 0));
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("tur.1", Today, match), Now.AddSeconds(-30)));
        _provider.Returns(Scoreboard("tur.1", Today, match with { Score = new Score(1, 0) }));
        _publisher.Fail = true;

        var delay = await CreatePoller("tur.1").PollAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(30), delay);
        Assert.Equal(new Score(1, 0), Assert.Single((await _store.GetAsync("tur.1", Today))!.Scoreboard.Matches).Score);
    }

    [Fact]
    public async Task After_a_restart_checks_yesterday_once_for_games_still_running()
    {
        // Restarted at 01:30 with nothing cached: a game from yesterday evening may still be in extra time.
        _provider.Returns(Scoreboard("uefa.champions", Yesterday, Match(MatchStatus.Live, Now.AddMinutes(-150))));
        _provider.Returns(Scoreboard("uefa.champions", Today));

        var delay = await CreatePoller("uefa.champions").PollAsync(CancellationToken.None);

        Assert.Equal([("uefa.champions", Today), ("uefa.champions", Yesterday)], _provider.Requests);
        Assert.Equal(TimeSpan.FromSeconds(30), delay);
    }

    [Fact]
    public async Task Stops_polling_yesterday_once_its_matches_are_finished()
    {
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("uefa.champions", Yesterday, Match(MatchStatus.Finished, Now.AddMinutes(-150))), Now.AddMinutes(-5)));
        _provider.Returns(Scoreboard("uefa.champions", Today));

        await CreatePoller("uefa.champions").PollAsync(CancellationToken.None);

        Assert.Equal([("uefa.champions", Today)], _provider.Requests);
    }

    [Fact]
    public async Task Watched_live_match_gets_its_detail_refreshed_and_pushed()
    {
        var live = Match(MatchStatus.Live, Now.AddMinutes(-30), score: new Score(1, 0));
        _provider.Returns(Scoreboard("tur.1", Today, live));
        _provider.Returns(Scoreboard("tur.1", Yesterday));
        _provider.Returns(new MatchDetail(live, [new MatchEvent(MatchEventType.YellowCard, "12'", TeamSide.Home, "Player", null)], []));
        _viewers.Watch("connection", "tur.1", live.Id);

        await CreatePoller("tur.1").PollAsync(CancellationToken.None);

        var pushed = Assert.Single(_publisher.PublishedDetails);
        Assert.Equal(live.Id, pushed.Detail.Match.Id);
        Assert.Single(pushed.Detail.Events);
        Assert.Equal(pushed, await _store.GetDetailAsync("tur.1", live.Id));
    }

    [Fact]
    public async Task What_somebody_else_had_loaded_reaches_the_open_pages_too_and_only_once()
    {
        var live = Match(MatchStatus.Live, Now.AddMinutes(-30), score: new Score(1, 0));
        _provider.Returns(Scoreboard("tur.1", Today, live));
        _provider.Returns(Scoreboard("tur.1", Yesterday));
        _viewers.Watch("connection", "tur.1", live.Id);

        // The notifications looked at the match a moment before the poller did.
        await _store.SetDetailAsync(new MatchDetailSnapshot(new MatchDetail(live, [], []), _time.GetUtcNow()));
        await CreatePoller("tur.1").PollAsync(CancellationToken.None);
        Assert.Single(_publisher.PublishedDetails);
        Assert.Empty(_provider.DetailRequests);

        _time.Advance(TimeSpan.FromSeconds(1));
        await CreatePoller("tur.1").PollAsync(CancellationToken.None);
        Assert.Single(_publisher.PublishedDetails);
    }

    [Fact]
    public async Task An_open_page_is_sent_what_changed_and_now_and_then_what_did_not()
    {
        var live = Match(MatchStatus.Live, Now.AddMinutes(-30), score: new Score(1, 0)) with { Clock = "30'" };
        _viewers.Watch("connection", "tur.1", live.Id);
        var refresher = CreateRefresher("tur.1");

        async Task<int> SentAfterAsync(TimeSpan time, params MatchEvent[] events)
        {
            // Read anew each time, as from the provider: equal, but never the same objects.
            _provider.Returns(new MatchDetail(live, [.. events], [], RatedMatch.Lineups()));
            _time.Advance(time);
            await refresher.RefreshAsync([live], CancellationToken.None);
            return _publisher.PublishedDetails.Count;
        }

        var card = new MatchEvent(MatchEventType.YellowCard, "12'", TeamSide.Home, "Player", null);
        var round = MatchDetailService.MinRefreshInterval;
        Assert.Equal(1, await SentAfterAsync(round));
        Assert.Equal(1, await SentAfterAsync(round));
        Assert.Equal(2, await SentAfterAsync(round, card));
        Assert.Equal(2, await SentAfterAsync(round, card));
        Assert.Equal(3, await SentAfterAsync(MatchViewerRegistry.RepeatAfter, card));
        Assert.Equal(5, _provider.DetailRequests.Count);
    }

    [Fact]
    public async Task The_ratings_go_along_with_a_pushed_detail()
    {
        var live = Match(MatchStatus.Live, Now.AddMinutes(-30), score: new Score(1, 0)) with { Clock = "30'" };
        _provider.Returns(Scoreboard("tur.1", Today, live));
        _provider.Returns(Scoreboard("tur.1", Yesterday));
        _provider.Returns(new MatchDetail(live, [], [], RatedMatch.Lineups()));
        _viewers.Watch("connection", "tur.1", live.Id);

        await CreatePoller("tur.1").PollAsync(CancellationToken.None);

        var pushed = Assert.Single(_publisher.PublishedDetails).Detail;
        Assert.Equal(RatingSource.CanliSkor, pushed.Ratings!.Source);
        Assert.NotNull(pushed.Ratings.ByPlayer["h1"].Value);

        // What is kept has none: they are added on the way to a page.
        Assert.Null((await _store.GetDetailAsync("tur.1", live.Id))!.Detail.Ratings);
    }

    [Fact]
    public async Task Details_are_only_refreshed_for_matches_someone_is_watching_and_that_are_in_play()
    {
        var live = Match(MatchStatus.Live, Now.AddMinutes(-30), score: new Score(1, 0));
        var finished = Match(MatchStatus.Finished, Now - LiveDetailRefresher.FollowFor, score: new Score(2, 2));
        _provider.Returns(Scoreboard("tur.1", Today, live, finished));
        _provider.Returns(Scoreboard("tur.1", Yesterday));
        _viewers.Watch("connection", "tur.1", finished.Id);

        await CreatePoller("tur.1").PollAsync(CancellationToken.None);

        Assert.Empty(_provider.DetailRequests);
        Assert.Empty(_publisher.PublishedDetails);
    }

    /// <summary>Statistics and ratings go on being corrected for a while. The page hears of it, once each time.</summary>
    [Fact]
    public async Task A_watched_match_that_has_just_ended_is_looked_at_now_and_then_and_pushed_when_something_changed()
    {
        var finished = Match(MatchStatus.Finished, Now.AddHours(-2), score: new Score(2, 2));
        _provider.Returns(Scoreboard("tur.1", Today, finished));
        _provider.Returns(Scoreboard("tur.1", Yesterday));
        _provider.Returns(new MatchDetail(finished, [], []));
        _viewers.Watch("connection", "tur.1", finished.Id);
        var poller = CreatePoller("tur.1");

        await poller.PollAsync(CancellationToken.None);
        await poller.PollAsync(CancellationToken.None);
        Assert.Single(_provider.DetailRequests);
        Assert.Single(_publisher.PublishedDetails);

        _time.Advance(MatchDetailService.SettlingRefreshAfter);
        _provider.Returns(new MatchDetail(finished, [], [new MatchStat(MatchStatType.Corners, 5, 4)]));
        await poller.PollAsync(CancellationToken.None);
        Assert.Equal(2, _provider.DetailRequests.Count);
        Assert.Equal(2, _publisher.PublishedDetails.Count);
    }

    [Fact]
    public async Task Failing_detail_refresh_does_not_fail_the_poll()
    {
        var live = Match(MatchStatus.Live, Now.AddMinutes(-30), score: new Score(1, 0));
        _provider.Returns(Scoreboard("tur.1", Today, live));
        _provider.Returns(Scoreboard("tur.1", Yesterday));
        _provider.FailDetails = true;
        _viewers.Watch("connection", "tur.1", live.Id);

        var delay = await CreatePoller("tur.1").PollAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromSeconds(30), delay);
        Assert.Empty(_publisher.PublishedDetails);
    }

    [Fact]
    public async Task Todays_matches_of_every_league_come_before_yesterdays()
    {
        await CreatePoller("tur.1", "eng.1").PollAsync(CancellationToken.None);

        Assert.Equal([("tur.1", Today), ("eng.1", Today), ("tur.1", Yesterday), ("eng.1", Yesterday)], _provider.Requests);
    }

    [Fact]
    public async Task A_slow_league_holds_up_neither_the_round_nor_the_next_ones()
    {
        string[] leagues = ["slow.1", "tur.1"];
        foreach (var league in leagues)
        {
            await _store.SetAsync(new ScoreboardSnapshot(Scoreboard(league, Yesterday), Now.AddHours(-1)));
        }

        var answer = _provider.HoldBack("slow.1", Today);
        _provider.Returns(Scoreboard("slow.1", Today, Match(MatchStatus.Live, Now.AddMinutes(-20), "slow.1")));
        _provider.Returns(Scoreboard("tur.1", Today, Match(MatchStatus.Live, Now.AddMinutes(-20))));

        var round = CreatePoller(leagues).PollAsync(CancellationToken.None);
        Assert.False(round.IsCompleted);
        _time.Advance(ScoreboardPoller.Patience);
        // The slow one has no answer yet, so the next look is soon.
        Assert.Equal(ScoreboardPoller.DueSlack, await round.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.NotNull(await _store.GetAsync("tur.1", Today));

        // Next rounds: the other league goes on in its rhythm, the slow one isn't asked a second time meanwhile.
        _time.Advance(TimeSpan.FromSeconds(30));
        await CreatePoller(leagues).PollAsync(CancellationToken.None);
        Assert.Equal([("slow.1", Today), ("tur.1", Today), ("tur.1", Today)], _provider.Requests);

        // Whenever its answer comes, it is taken in.
        answer.SetResult();
        await Eventually(async () => await _store.GetAsync("slow.1", Today) is not null);
        _time.Advance(TimeSpan.FromSeconds(30));
        await CreatePoller(leagues).PollAsync(CancellationToken.None);
        Assert.Equal(2, _provider.Requests.Count(r => r.LeagueCode == "slow.1"));
    }

    [Fact]
    public async Task Only_a_few_leagues_are_fetched_at_once()
    {
        string[] leagues = [.. Enumerable.Range(1, 7).Select(n => $"l{n}.1")];
        var answers = leagues.Select(league => _provider.HoldBack(league, Today)).ToList();

        var round = CreatePoller(leagues).PollAsync(CancellationToken.None);
        Assert.Equal(PollSchedule.MaxParallelFetches, _provider.Requests.Count);

        answers[0].SetResult();
        await Eventually(() => Task.FromResult(_provider.Requests.Count == PollSchedule.MaxParallelFetches + 1));
        answers.Skip(1).ToList().ForEach(answer => answer.SetResult());
        await round.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task An_unexpected_error_in_one_league_is_its_own_and_it_is_tried_again()
    {
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("tur.1", Yesterday), Now.AddHours(-1)));
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("eng.1", Yesterday), Now.AddHours(-1)));
        _provider.HoldBack("tur.1", Today).SetException(new InvalidOperationException("a bug"));
        _provider.Returns(Scoreboard("eng.1", Today));

        Assert.Equal(TimeSpan.FromMinutes(1), await CreatePoller("tur.1", "eng.1").PollAsync(CancellationToken.None));
        Assert.NotNull(await _store.GetAsync("eng.1", Today));
    }

    [Fact]
    public async Task A_shutdown_ends_the_round_without_an_answer()
    {
        _provider.HoldBack("tur.1", Today);
        using var stopping = new CancellationTokenSource();

        var round = CreatePoller("tur.1").PollAsync(stopping.Token);
        await stopping.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => round.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task The_first_scoreboard_of_a_day_is_announced_as_a_list_but_not_as_changes()
    {
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("tur.1", Yesterday), Now.AddHours(-1)));
        // Already two goals: they were scored before the server started and are nothing new.
        var match = Match(MatchStatus.Live, Now.AddMinutes(-20), score: new Score(2, 0));
        _provider.Returns(Scoreboard("tur.1", Today, match));

        await CreatePoller("tur.1").PollAsync(CancellationToken.None);
        Assert.Equal([("tur.1", Today)], _publisher.ListsChanged);
        Assert.Empty(_publisher.Published);

        // The same matches again: nobody has to load anything, whatever happens in them.
        _provider.Returns(Scoreboard("tur.1", Today, match with { Clock = "50'", Score = new Score(2, 1) }));
        _time.Advance(TimeSpan.FromSeconds(30));
        await CreatePoller("tur.1").PollAsync(CancellationToken.None);
        Assert.Single(_publisher.ListsChanged);
        Assert.Single(_publisher.Published);
    }

    [Fact]
    public async Task The_round_before_midnight_is_followed_by_one_right_after_it()
    {
        // 23:50 in Istanbul and nothing on: normally the next round would be in a quarter of an hour.
        _time.SetUtcNow(new DateTimeOffset(2026, 10, 4, 20, 50, 0, TimeSpan.Zero));
        await _store.SetAsync(new ScoreboardSnapshot(Scoreboard("tur.1", Yesterday), Now));
        _provider.Returns(Scoreboard("tur.1", Today));

        Assert.Equal(TimeSpan.FromMinutes(10), await CreatePoller("tur.1").PollAsync(CancellationToken.None));

        _time.Advance(TimeSpan.FromMinutes(10));
        await CreatePoller("tur.1").PollAsync(CancellationToken.None);
        Assert.Contains(("tur.1", Today.AddDays(1)), _provider.Requests);
    }

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail("It didn't happen within two seconds.");
    }
}
