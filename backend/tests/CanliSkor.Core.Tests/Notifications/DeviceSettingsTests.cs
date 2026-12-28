using CanliSkor.Core.Domain;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Options;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Core.Tests.Notifications;

/// <summary>What a device decides for itself: the hours without notifications, and that they don't give the score away.</summary>
public class DeviceSettingsTests
{
    // 22:00 in Istanbul.
    private static readonly DateTimeOffset Kickoff = new(2026, 10, 9, 19, 0, 0, TimeSpan.Zero);
    private const string Crest = "https://a.espncdn.com/home.png";

    private readonly FakeTimeProvider _time = new(Kickoff.AddMinutes(-30));
    private readonly FakeMatchStore _store = new();
    private readonly FakeFootballDataProvider _provider = new();
    private readonly RecordingPushSender _sender = new();
    private readonly PushSubscriberRegistry _subscribers = new(new FakePushSubscriberStore(), TimeProvider.System);
    private readonly MatchNotifier _notifier;
    private int _browsers;

    public DeviceSettingsTests()
    {
        var followed = TestOptions.Leagues("tur.1");
        var gate = new OnDemandFetchGate();
        var misses = new ProviderMisses(_time);
        _notifier = new MatchNotifier(
            _subscribers, new NotificationLog(), _sender, _store,
            new MatchDetailService(_provider, _store, gate, misses, followed,
                new StaticOptionsMonitor<PollingOptions>(TestOptions.Polling()), _time, NullLogger<MatchDetailService>.Instance),
            new LeagueInfoService(_provider, _store, gate, misses, followed, _time, NullLogger<LeagueInfoService>.Instance),
            followed, _time, NullLogger<MatchNotifier>.Instance);
    }

    [Theory]
    [InlineData(1, 8, "00:59", false)]
    [InlineData(1, 8, "01:00", true)]
    [InlineData(1, 8, "07:59", true)]
    [InlineData(1, 8, "08:00", false)]
    [InlineData(23, 7, "22:59", false)]
    [InlineData(23, 7, "23:00", true)]
    [InlineData(23, 7, "03:00", true)]
    [InlineData(23, 7, "07:00", false)]
    [InlineData(22, 0, "23:59", true)]
    [InlineData(22, 0, "00:00", false)]
    public void Quiet_hours_go_by_Istanbuls_clock_and_across_midnight(int from, int to, string clock, bool isQuiet)
    {
        var moment = new DateTimeOffset(new DateOnly(2026, 10, 9), TimeOnly.Parse(clock, System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromHours(3));

        Assert.Equal(isQuiet, QuietHours.Between(from, to)!.Contains(moment.ToUniversalTime()));
    }

    [Theory]
    [InlineData(null, 8)]
    [InlineData(1, null)]
    [InlineData(-1, 8)]
    [InlineData(1, 24)]
    [InlineData(8, 8)]
    public void Anything_else_is_no_quiet_hours(int? from, int? to) => Assert.Null(QuietHours.Between(from, to));

    [Fact]
    public async Task Nothing_is_sent_in_the_quiet_hours_and_what_is_still_news_right_after_them()
    {
        var asleep = Follow(quiet: new QuietHours(22, 23));
        var awake = Follow();
        await PlayAsync(minutes: 0, new Score(0, 0));
        Assert.Equal(["Kick-off: Home - Away"], TitlesOf(awake));

        // A goal long before the end of them, and one in their last minutes.
        await PlayAsync(minutes: 20, new Score(1, 0), Goal("g1", "20'"));
        await PlayAsync(minutes: 57, new Score(2, 0), Goal("g1", "20'"), Goal("g2", "41'"));
        Assert.Empty(TitlesOf(asleep));
        Assert.Equal(3, TitlesOf(awake).Count);

        await PlayAsync(minutes: 60, new Score(2, 0), Goal("g1", "20'"), Goal("g2", "41'"));
        await PlayAsync(minutes: 61, new Score(2, 0), Goal("g1", "20'"), Goal("g2", "41'"));

        Assert.Equal(["Home [2] - 0 Away"], TitlesOf(asleep));
        Assert.Equal(3, TitlesOf(awake).Count);
    }

    [Fact]
    public async Task Line_ups_nobody_may_be_told_about_are_not_looked_for()
    {
        Follow(quiet: new QuietHours(21, 23));
        await _store.SetAsync(new ScoreboardSnapshot(
            TestData.Scoreboard("tur.1", new DateOnly(2026, 10, 9), TestData.Match(MatchStatus.Scheduled, Kickoff)), _time.GetUtcNow()));

        await _notifier.RunAsync(CancellationToken.None);

        Assert.Empty(_provider.DetailRequests);
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task Whoever_hides_scores_is_told_at_the_same_moments_without_one()
    {
        var hiding = Follow(hideScores: true);
        var other = Follow();

        await PlayAsync(minutes: 0, new Score(0, 0));
        await PlayAsync(minutes: 20, new Score(1, 0), Goal("g1", "20'"));
        await PlayAsync(minutes: 30, new Score(1, 0), Goal("g1", "20'"), Red);
        await PlayAsync(minutes: 46, MatchStatus.HalfTime, new Score(1, 0), Goal("g1", "20'"), Red);
        await PlayAsync(minutes: 62, new Score(1, 0), Goal("g1", "20'"), Red);
        // Taken back.
        await PlayAsync(minutes: 65, new Score(0, 0), Red);
        await PlayAsync(minutes: 110, MatchStatus.Finished, new Score(0, 0), Red);

        Assert.Equal(
            ["Kick-off: Home - Away", "Home - Away", "Home - Away", "Half-time: Home - Away", "Second half: Home - Away", "Home - Away", "Full-time: Home - Away"],
            TitlesOf(hiding));
        Assert.Equal(
            ["Kick-off: Home - Away", "Home [1] - 0 Away", "🟥 Red card! Home - Away", "Half-time: Home 1 - 0 Away", "Second half: Home 1 - 0 Away", "Home 0 - 0 Away", "Full-time: Home 0 - 0 Away"],
            TitlesOf(other));

        var news = SentTo(hiding).Where(sent => sent.Title == "Home - Away").ToList();
        // One takes the other's place, and neither the crest nor the words say whose news it is.
        Assert.Single(news.Select(sent => sent.Tag).Distinct());
        Assert.All(news, sent => Assert.Equal((null, "Something happened in the match. Tap to see it."), (sent.Icon, sent.Body)));
        Assert.DoesNotContain(SentTo(hiding), sent => sent.Body.Contains("Player", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("tr")]
    [InlineData("en")]
    public void No_text_for_whoever_hides_scores_has_a_score_in_it(string language)
    {
        var match = TestData.Match(MatchStatus.Finished, Kickoff, score: new Score(7, 8));
        var goal = Goal("g1", "20'") with { RelatedPlayer = "Player 11", RelatedPlayerId = "11" };
        var score = new Score(7, 8);
        PushNotification[] all =
        [
            MatchNotificationText.HalfTime(match, language, Crest),
            MatchNotificationText.SecondHalf(match, language, Crest),
            MatchNotificationText.FullTime(match, language, Crest),
            MatchNotificationText.Event(match, goal, score, "g1", language)!,
            MatchNotificationText.Event(match, Red, score, "r1", language)!,
            MatchNotificationText.GoalWithoutScorer(match, TeamSide.Home, score, "g1", language),
            MatchNotificationText.GoalDisallowed(match, TeamSide.Home, goal, score, "g1", language),
            MatchNotificationText.Assist(match, goal, score, "g1", language),
            MatchNotificationText.Ratings(match, [new PlayerRatingNews("Player 10", 6.5m, true)], "CanlıSkor", language, Crest),
        ];
        var hiding = Browser(hideScores: true);

        Assert.All(all, notification =>
        {
            var hidden = notification.For(hiding);
            Assert.DoesNotContain('7', hidden.Title + hidden.Body);
            Assert.DoesNotContain('8', hidden.Title + hidden.Body);
            Assert.Contains("Home - Away", hidden.Title + hidden.Body, StringComparison.Ordinal);
            Assert.Equal(notification.Url, hidden.Url);
            Assert.Same(notification, notification.For(Browser()));
        });
    }

    [Fact]
    public void Both_make_a_subscriber_a_different_one()
    {
        var browser = Browser();

        Assert.False(browser.SameAs(browser with { Quiet = new QuietHours(1, 8) }));
        Assert.False(browser.SameAs(browser with { HideScores = true }));
        Assert.True((browser with { Quiet = new QuietHours(1, 8) }).SameAs(browser with { Quiet = new QuietHours(1, 8) }));
    }

    private Task PlayAsync(int minutes, Score score, params MatchEvent[] events) => PlayAsync(minutes, MatchStatus.Live, score, events);

    /// <summary>The match goes on as it was until so many minutes after the kickoff, and then is like this.</summary>
    private async Task PlayAsync(int minutes, MatchStatus status, Score score, params MatchEvent[] events)
    {
        while (minutes > 0 && _time.GetUtcNow() < Kickoff.AddMinutes(minutes - 1))
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            await _notifier.RunAsync(CancellationToken.None);
        }

        _time.SetUtcNow(Kickoff.AddMinutes(minutes));
        var match = TestData.Match(status, Kickoff, score: score) with { Id = "77", Clock = $"{Math.Max(1, minutes)}'" };
        await _store.SetAsync(new ScoreboardSnapshot(TestData.Scoreboard("tur.1", new DateOnly(2026, 10, 9), match), _time.GetUtcNow()));
        _provider.Returns(new MatchDetail(match, events, []));
        await _notifier.RunAsync(CancellationToken.None);
    }

    private static MatchEvent Goal(string id, string clock) => new(MatchEventType.Goal, clock, TeamSide.Home, "Player 10", null, Id: id, PlayerId: "10");

    private static MatchEvent Red => new(MatchEventType.RedCard, "30'", TeamSide.Home, "Player 12", null, Id: "r1", PlayerId: "12");

    private string Follow(QuietHours? quiet = null, bool hideScores = false)
    {
        var browser = Browser(quiet, hideScores);
        // The fake store answers at once, so there is nothing to wait for.
        _subscribers.RegisterAsync(browser).GetAwaiter().GetResult();
        return browser.Endpoint;
    }

    private PushSubscriber Browser(QuietHours? quiet = null, bool hideScores = false) => new(
        $"https://fcm.googleapis.com/fcm/send/{++_browsers}", "p256dh", "auth", "en", new HashSet<string> { "1" }, new HashSet<string>(),
        KickoffReminder: true, LineupAlerts: true)
    {
        Quiet = quiet,
        HideScores = hideScores,
    };

    private List<PushNotification> SentTo(string endpoint) =>
        [.. _sender.Sent.Where(sent => sent.Subscriber.Endpoint == endpoint).Select(sent => sent.Notification)];

    private List<string> TitlesOf(string endpoint) => [.. SentTo(endpoint).Select(sent => sent.Title)];
}
