using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Options;
using CanliSkor.Core.Services;
using CanliSkor.Core.Tests.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static CanliSkor.Core.Tests.Services.RatedMatch;

namespace CanliSkor.Core.Tests.Notifications;

/// <summary>The final ratings, some time after the match, to whoever follows its players.</summary>
public class PlayerRatingNotifierTests
{
    private readonly FakeTimeProvider _time = new(Kickoff.AddMinutes(30));
    private readonly FakeMatchStore _store = new();
    private readonly FakeFootballDataProvider _provider = new();
    private readonly RecordingPushSender _sender = new();
    private readonly PushSubscriberRegistry _subscribers = new(new FakePushSubscriberStore(), TimeProvider.System);
    private readonly Others _others = new();
    private readonly AwaitedRatings _awaited = new();
    private PlayerRatingNotifier _notifier;

    public PlayerRatingNotifierTests() => _notifier = Started();

    [Fact]
    public async Task The_ratings_are_told_once_they_are_final_and_only_once()
    {
        Follow("tr", ("h7", PlayerAlerts.All));
        await PlayAsync();
        Assert.Equal([("eng.1", "1")], _awaited.Matches);

        _others.Given = Given(isFinal: false, ("h7", 7.9m), ("h2", 6.5m));
        await RunAsync(minutes: 30);
        Assert.Empty(_sender.Sent);

        _others.Given = Given(isFinal: true, ("h7", 8.4m), ("h2", 6.5m));
        await RunAsync(minutes: 30);

        var (_, notification) = Assert.Single(_sender.Sent);
        Assert.Equal("🏆 Maçın Oyuncusu: h7 8,4", notification.Title);
        Assert.Equal("Home 1 - 1 Away · Kaynak: API-Football", notification.Body);
        Assert.Equal("/?league=eng.1&match=1&tab=lineups", notification.Url);
        // Nobody waits for it any more, so no more requests are spent on it.
        Assert.Empty(_awaited.Matches);
    }

    [Fact]
    public async Task Everybody_gets_what_they_chose_all_players_of_a_match_in_one()
    {
        var several = Follow("en", ("h2", PlayerAlerts.All), ("a3", PlayerAlerts.All), ("h7", PlayerAlerts.All));
        var ratingOnly = Follow("en", ("h7", PlayerAlerts.Rating));
        var bestOnly = Follow("en", ("h7", PlayerAlerts.Best));
        Follow("en", ("h2", PlayerAlerts.Best), ("a3", PlayerAlerts.Goal));
        // Stayed on the bench.
        Follow("en", ("h12", PlayerAlerts.All));
        await PlayAsync();

        _others.Given = Given(isFinal: true, ("h7", 8.4m), ("h2", 6.5m), ("a3", 7m));
        await RunAsync(minutes: 5);

        Assert.Equal(3, _sender.Sent.Count);
        Assert.Equal(("⭐ Your players' ratings", "🏆 h7 8.4 · a3 7.0 · h2 6.5\nHome 1 - 1 Away · Source: API-Football"), To(several));
        Assert.Equal("⭐ Match rating: h7 8.4", To(ratingOnly).Title);
        Assert.Equal("🏆 Man of the match: h7", To(bestOnly).Title);
    }

    [Fact]
    public async Task Our_own_are_worked_out_from_the_settled_numbers()
    {
        _notifier = Started(own: true, others: false);
        var follower = Follow("en", ("h7", PlayerAlerts.Rating));
        await PlayAsync();

        _time.SetUtcNow(Kickoff + PlayerRatings.SettledAfter - TimeSpan.FromMinutes(5));
        var before = _provider.DetailRequests.Count;
        await RunAsync(minutes: 4);
        Assert.Empty(_sender.Sent);
        Assert.Equal(before, _provider.DetailRequests.Count);

        await RunAsync(minutes: 5);
        Assert.StartsWith("⭐ Match rating: h7 ", To(follower).Title);
        Assert.EndsWith("Source: CanlıSkor Rating", To(follower).Body);
        Assert.Equal(before + 1, _provider.DetailRequests.Count);
        Assert.Single(_sender.Sent);
    }

    [Fact]
    public async Task Numbers_that_are_not_there_yet_are_looked_for_again_in_ten_minutes_and_given_up_in_the_evening()
    {
        _notifier = Started(own: true, others: false);
        Follow("en", ("h7", PlayerAlerts.Rating));
        await PlayAsync();
        // All that is known are goals and cards, which make no rating.
        _provider.Returns(Snapshot(MatchStatus.Finished, "90'", Lineups(Outline)).Detail);
        _time.SetUtcNow(Kickoff + PlayerRatings.SettledAfter);
        var before = _provider.DetailRequests.Count;

        await RunAsync(minutes: 30);
        Assert.Equal(before + 3, _provider.DetailRequests.Count);

        await RunAsync(minutes: 200);
        var given_up = _provider.DetailRequests.Count;
        await RunAsync(minutes: 60);
        Assert.Equal(given_up, _provider.DetailRequests.Count);
        Assert.Empty(_sender.Sent);
        Assert.Empty(_awaited.Matches);
    }

    [Fact]
    public async Task After_a_restart_a_match_that_may_have_been_told_already_is_left_alone()
    {
        Follow("en", ("h7", PlayerAlerts.All));
        await PlayAsync();
        _others.Given = Given(isFinal: true, ("h7", 8.4m));
        _time.SetUtcNow(Kickoff + PlayerRatings.SettledAfter);
        _notifier = Started();

        await RunAsync(minutes: 10);

        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task Switched_off_or_with_nobody_interested_nothing_is_asked_for()
    {
        Follow("en", ("h7", PlayerAlerts.All & ~(PlayerAlerts.Rating | PlayerAlerts.Best)));
        await PlayAsync();
        _others.Given = Given(isFinal: true, ("h7", 8.4m));
        await RunAsync(minutes: 5);
        Assert.Empty(_awaited.Matches);

        _notifier = Started(own: false, others: false);
        Follow("en", ("h7", PlayerAlerts.All));
        var before = _provider.DetailRequests.Count;
        await RunAsync(minutes: 5);
        Assert.Empty(_awaited.Matches);
        Assert.Equal(before, _provider.DetailRequests.Count);
        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task A_phone_that_could_not_be_reached_is_tried_again_for_a_while()
    {
        Follow("en", ("h7", PlayerAlerts.All));
        await PlayAsync();
        _others.Given = Given(isFinal: true, ("h7", 8.4m));
        _sender.Outcome = PushOutcome.Failed;
        await RunAsync(minutes: 60);
        Assert.InRange(_sender.Sent.Count, 5, 15);
    }

    [Fact]
    public async Task A_muted_match_has_no_ratings_either()
    {
        Follow("en", ["1"], ("h7", PlayerAlerts.All));
        await PlayAsync();
        _others.Given = Given(isFinal: true, ("h7", 8.4m));
        await RunAsync(minutes: 5);
        Assert.Empty(_sender.Sent);
    }

    /// <summary>The match from its half hour, when somebody looks at it, to its end.</summary>
    private async Task PlayAsync()
    {
        var live = Snapshot(clock: "30'").Detail;
        await ShowAsync(live);
        _log.RecordPlayers("1", MatchPlayers.Of(live.Lineups!, _time.GetUtcNow()));
        await RunAsync(minutes: 1);

        _time.SetUtcNow(Kickoff.AddMinutes(115));
        await ShowAsync(Snapshot(MatchStatus.Finished, "90'").Detail);
        await RunAsync(minutes: 1);
    }

    private async Task ShowAsync(MatchDetail detail)
    {
        _provider.Returns(detail);
        await _store.SetAsync(new ScoreboardSnapshot(TestData.Scoreboard("eng.1", DateOnly.FromDateTime(Kickoff.UtcDateTime), detail.Match), _time.GetUtcNow()));
    }

    private async Task RunAsync(int minutes)
    {
        for (var i = 0; i < minutes; i++)
        {
            await _notifier.RunAsync(CancellationToken.None);
            _time.Advance(TimeSpan.FromMinutes(1));
        }
    }

    private NotificationLog _log = new();

    private PlayerRatingNotifier Started(bool own = false, bool others = true)
    {
        var followed = TestOptions.Leagues("eng.1");
        _log = new NotificationLog();
        return new PlayerRatingNotifier(
            _subscribers, _log, _sender, _store,
            new MatchDetailService(_provider, _store, new OnDemandFetchGate(), new ProviderMisses(_time), followed,
                new StaticOptionsMonitor<PollingOptions>(TestOptions.Polling()), _time, NullLogger<MatchDetailService>.Instance),
            new FakeMatchDetailEnricher(),
            new PlayerRatings(Microsoft.Extensions.Options.Options.Create(new PlayerRatingOptions { Own = own }), _time, others ? _others : null),
            _awaited, new RatingWatch(), followed, _time, NullLogger<PlayerRatingNotifier>.Instance);
    }

    /// <summary>Everybody who played is rated, whoever isn't named with a 6.</summary>
    private static MatchRatings Given(bool isFinal, params (string Id, decimal Value)[] players)
    {
        var all = Enumerable.Range(1, 11).SelectMany(number => new[] { $"h{number}", $"a{number}" }).ToDictionary(id => id, _ => 6m);
        foreach (var (id, value) in players)
        {
            all[id] = value;
        }

        return new MatchRatings(
            "eng.1", "1", RatingSource.ApiFootball, Kickoff.AddHours(3), isFinal,
            all.ToDictionary(player => player.Key, player => new PlayerRating(player.Value, [])));
    }

    private string Follow(string language, params (string Id, PlayerAlerts Alerts)[] players) => Follow(language, [], players);

    private string Follow(string language, string[] mutedMatchIds, params (string Id, PlayerAlerts Alerts)[] players)
    {
        var browser = new PushSubscriber(
            $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}", "p256dh", "auth", language, new HashSet<string>(), new HashSet<string>(),
            KickoffReminder: false, LineupAlerts: false, MutedMatchIds: new HashSet<string>(mutedMatchIds))
        {
            Players = players.ToDictionary(player => player.Id, player => player.Alerts),
        };
        _subscribers.RegisterAsync(browser).GetAwaiter().GetResult();
        return browser.Endpoint;
    }

    private (string Title, string Body) To(string endpoint)
    {
        var (_, notification) = Assert.Single(_sender.Sent, sent => sent.Subscriber.Endpoint == endpoint);
        return (notification.Title, notification.Body);
    }

    private sealed class Others : IMatchRatings
    {
        public MatchRatings? Given { get; set; }

        public Task<IReadOnlyList<(string LeagueCode, string MatchId)>> RefreshAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<(string, string)>>([]);

        public MatchRatings? Get(string leagueCode, string matchId) => Given;
    }
}
