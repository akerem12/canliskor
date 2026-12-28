using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Options;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Core.Tests.Notifications;

/// <summary>What <see cref="MatchNotifier"/> tells whoever follows a player.</summary>
public class PlayerNotificationTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 9, 16, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 10, 9);
    private static readonly TimeSpan Round = TimeSpan.FromSeconds(15);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeMatchStore _store = new();
    private readonly FakeFootballDataProvider _provider = new();
    private readonly RecordingPushSender _sender = new();
    private readonly PushSubscriberRegistry _subscribers = new(new FakePushSubscriberStore(), TimeProvider.System);
    private MatchNotifier _notifier;
    private int _browsers;

    public PlayerNotificationTests() => _notifier = Started();

    // Before the match

    [Fact]
    public async Task Says_who_starts_and_who_is_on_the_bench()
    {
        var match = Playing(TestData.Match(MatchStatus.Scheduled, Now.AddMinutes(60)));
        _provider.Returns(Squad("1", "10", "11"));
        _provider.Returns(Squad("2", "20"));
        Follow("10");
        Follow("20", language: "tr");
        _provider.Returns(new MatchDetail(match, [], []));
        await RunAsync();
        Assert.Empty(_sender.Sent);

        _time.Advance(MatchNotifier.LineupCheckInterval);
        _provider.Returns(Detail(match, Lineups(starting: ["10", "11"], bench: ["20"])));
        await RunAsync();
        await RunAsync();

        Assert.Equal(["📋 Player 10 starts", "📋 Player 20 Yedek"], Titles.Order());
        Assert.All(_sender.Sent, sent => Assert.EndsWith("&tab=lineups", sent.Notification.Url));
    }

    [Fact]
    public async Task Several_players_in_one_line_up_are_one_notification()
    {
        var match = Playing(TestData.Match(MatchStatus.Scheduled, Now.AddMinutes(60)));
        _provider.Returns(Squad("1", "10", "11", "12"));
        _provider.Returns(Squad("2", "20"));
        _provider.Returns(Detail(match, Lineups(starting: ["10", "11"], bench: ["12"])));
        Follow(["10", "11", "12"], language: "tr");

        await RunAsync();

        var (_, notification) = Assert.Single(_sender.Sent);
        Assert.Equal("📋 Oyuncuların Kadroda", notification.Title);
        Assert.Equal("Home - Away\nİlk 11: Player 10, Player 11 · Yedek: Player 12", notification.Body);
    }

    [Fact]
    public async Task Whoever_follows_the_match_too_gets_the_line_ups_once_with_their_player_in_it()
    {
        var match = Playing(TestData.Match(MatchStatus.Scheduled, Now.AddMinutes(60)));
        _provider.Returns(Squad("1", "10"));
        _provider.Returns(Squad("2", "20"));
        _provider.Returns(Detail(match, Lineups(starting: ["10"], bench: ["20"])));
        Follow("10", teamIds: ["1"]);

        await RunAsync();
        await RunAsync();

        var (_, notification) = Assert.Single(_sender.Sent);
        Assert.Equal("📋 Line-ups are out", notification.Title);
        Assert.Equal("Home - Away\nStarting: Player 10", notification.Body);
    }

    [Fact]
    public async Task A_match_none_of_the_players_can_play_in_costs_the_two_squads_and_nothing_more()
    {
        Playing(TestData.Match(MatchStatus.Scheduled, Now.AddMinutes(60)));
        _provider.Returns(Squad("1", "10"));
        _provider.Returns(Squad("2", "20"));
        Follow("99");

        await RunAsync(rounds: 20);

        Assert.Empty(_provider.DetailRequests);
        Assert.Equal(["roster:tur.1:1", "roster:tur.1:2"], _provider.InfoRequests.Order());
    }

    [Fact]
    public async Task Nobody_following_players_costs_nothing_at_all()
    {
        Playing(TestData.Match(MatchStatus.Scheduled, Now.AddMinutes(60)), InPlay());
        FollowTeam("77");

        await RunAsync(rounds: 20);

        Assert.Empty(_provider.DetailRequests);
        Assert.Empty(_provider.InfoRequests);
    }

    [Fact]
    public async Task A_squad_that_could_not_be_loaded_is_tried_again_and_nobody_waits_for_it()
    {
        var match = Playing(TestData.Match(MatchStatus.Scheduled, Now.AddMinutes(70)));
        _provider.FailSquads = true;
        Follow("10");
        await RunAsync();
        Assert.Empty(_sender.Sent);

        _provider.FailSquads = false;
        _provider.Returns(Squad("1", "10"));
        _provider.Returns(Squad("2", "20"));
        _provider.Returns(Detail(match, Lineups(starting: ["10"], bench: [])));
        _time.Advance(MatchNotifier.SquadRetry);
        await RunAsync();

        Assert.Equal(["📋 Player 10 starts"], Titles);
    }

    // A goal

    [Fact]
    public async Task A_goal_is_one_notification_however_many_reasons_there_are_to_send_it()
    {
        var match = await PlayingAsync();
        var both = Follow(["10", "11"], teamIds: ["1"], matchIds: [match.Id]);
        var scorer = Follow("10");
        var assister = Follow("11");
        var team = FollowTeam("2");
        await RunAsync();
        _sender.Sent.Clear();

        Score(match, Goal("g1", "10", "11"));
        await RunAsync(rounds: 3);

        Assert.Equal(4, _sender.Sent.Count);
        Assert.Equal(("Home [1] - 0 Away", "⚽ 2' Player 10 · Assist: Player 11"), To(both));
        Assert.Equal(("Home [1] - 0 Away", "⚽ 2' Player 10"), To(scorer));
        Assert.Equal(("🅰️ Assist: Player 11", "⚽ 2' Player 10 · Home [1] - 0 Away"), To(assister));
        Assert.Equal(("Home [1] - 0 Away", "⚽ 2' Player 10"), To(team));
    }

    [Fact]
    public async Task Only_what_was_chosen_is_sent()
    {
        var match = await PlayingAsync();
        Follow(new Dictionary<string, PlayerAlerts> { ["10"] = PlayerAlerts.Assist | PlayerAlerts.Card, ["11"] = PlayerAlerts.All & ~PlayerAlerts.Assist });
        await RunAsync();

        Score(match, Goal("g1", "10", "11"));
        await RunAsync();

        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task An_own_goal_is_not_the_players_goal()
    {
        var match = await PlayingAsync();
        Follow("20");
        await RunAsync();

        Score(match, Goal("g1", "20", null) with { Type = MatchEventType.OwnGoal });
        await RunAsync();

        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task An_assist_known_later_than_the_goal_is_still_told()
    {
        var match = await PlayingAsync();
        var follower = Follow(["10", "11"]);
        await RunAsync();
        Score(match, Goal("g1", "10", null));
        await RunAsync();

        Score(match, Goal("g1", "10", "11"));
        await RunAsync(rounds: 3);

        Assert.Equal(["Home [1] - 0 Away", "🅰️ Assist: Player 11"], Titles);
        Assert.Equal("🅰️ Assist: Player 11", To(follower).Title);
    }

    [Fact]
    public async Task A_goal_told_without_a_scorer_reaches_whoever_follows_him_once_the_name_is_there()
    {
        var match = await PlayingAsync();
        FollowTeam("1");
        var follower = Follow("10");
        await RunAsync();
        // The score is ahead of the entry for longer than anybody waits.
        Playing(match = match with { Score = new Score(1, 0) });
        _provider.Returns(Detail(match, Lineups(["10", "11", "20"], [])));
        await RunAsync();
        _time.Advance(MatchNotifier.NameWait);
        await RunAsync();
        Assert.Single(_sender.Sent);

        Score(match, Goal("g1", "10", null));
        await RunAsync(rounds: 2);

        Assert.Equal(2, _sender.Sent.Count);
        Assert.Equal("Home [1] - 0 Away", To(follower).Title);
    }

    [Fact]
    public async Task When_the_goal_was_somebody_elses_whoever_was_told_hears_so()
    {
        var match = await PlayingAsync();
        var wrong = Follow("10");
        var right = Follow("11");
        var team = FollowTeam("1");
        await RunAsync();
        _sender.Sent.Clear();
        Score(match, Goal("g1", "10", null));
        await RunAsync();

        Score(match, Goal("g1", "11", null));
        await RunAsync(rounds: 3);

        Assert.Equal(4, _sender.Sent.Count);
        Assert.Equal(("✏️ Correction: goal by Player 11", "2' not Player 10 · Home - Away"), To(wrong));
        Assert.Equal(("Home [1] - 0 Away", "⚽ 2' Player 11"), To(right));
        Assert.Equal(("Home [1] - 0 Away", "⚽ 2' Player 10"), To(team));
        // It takes the place of the wrong one on the screen.
        Assert.Single(_sender.Sent.Select(sent => sent.Notification.Tag).Distinct());
    }

    [Fact]
    public async Task A_goal_that_does_not_count_is_taken_back_with_whoever_was_told()
    {
        var match = await PlayingAsync();
        var scorer = Follow("10");
        var assister = Follow("11");
        Follow("20");
        await RunAsync();
        Score(match, Goal("g1", "10", "11"));
        await RunAsync();

        Score(match);
        await RunAsync(rounds: 3);

        Assert.Equal(4, _sender.Sent.Count);
        Assert.Equal("Home 0 - 0 Away", To(scorer).Title);
        Assert.Equal("Home 0 - 0 Away", To(assister).Title);
    }

    // Cards and substitutions

    [Fact]
    public async Task A_yellow_card_is_for_the_players_followers_only_and_a_second_one_is_the_red_one()
    {
        var match = await PlayingAsync();
        var player = Follow("10");
        var team = FollowTeam("1");
        await RunAsync();
        _sender.Sent.Clear();

        Events(match, Card(MatchEventType.YellowCard, "10", "c1"));
        await RunAsync(rounds: 2);
        Assert.Equal(("🟨 Yellow card: Player 10", "20' Home - Away"), To(player));
        Assert.Single(_sender.Sent);

        Events(match, Card(MatchEventType.YellowCard, "10", "c1"), Card(MatchEventType.YellowCard, "10", "c2"), Card(MatchEventType.RedCard, "10", "c3"));
        await RunAsync(rounds: 20);
        Assert.Equal(3, _sender.Sent.Count);
        Assert.StartsWith("🟥", To(player).Title);
        Assert.Equal(To(player), To(team));
    }

    [Fact]
    public async Task A_card_is_taken_back_once_it_has_been_gone_for_a_while()
    {
        var match = await PlayingAsync();
        var follower = Follow("10");
        await RunAsync();
        Events(match, Card(MatchEventType.YellowCard, "10", "c1"), Card(MatchEventType.YellowCard, "20", "c2"));
        await RunAsync();

        // Gone for a moment, as entries often are.
        Events(match, Card(MatchEventType.YellowCard, "20", "c2"));
        await RunAsync();
        Events(match, Card(MatchEventType.YellowCard, "10", "c1b"), Card(MatchEventType.YellowCard, "20", "c2"));
        _time.Advance(MatchNotifier.CardGoneFor);
        await RunAsync(rounds: 3);
        Assert.Single(_sender.Sent);

        Events(match, Card(MatchEventType.YellowCard, "20", "c2"));
        await RunAsync(rounds: 6);
        Assert.Single(_sender.Sent);
        await RunAsync(rounds: 6);
        Assert.Equal(2, _sender.Sent.Count);
        Assert.Equal(("↩️ Card taken back: Player 10", "20' yellow card · Home - Away"), To(follower));
    }

    [Fact]
    public async Task A_substitution_is_one_notification_for_whoever_follows_both()
    {
        var match = await PlayingAsync();
        var both = Follow(["10", "12"], language: "tr");
        var on = Follow("12");
        var off = Follow("10");
        await RunAsync();

        var sub = new MatchEvent(MatchEventType.Substitution, "60'", TeamSide.Home, "Player 12", "Player 10", Id: "s1", PlayerId: "12", RelatedPlayerId: "10");
        Events(match, sub);
        await RunAsync(rounds: 3);

        Assert.Equal(3, _sender.Sent.Count);
        Assert.Equal(("🔁 Player 12 Girdi, Player 10 Çıktı", "60' Home - Away"), To(both));
        Assert.Equal(("🔼 Coming on: Player 12", "60' for Player 10 · Home - Away"), To(on));
        Assert.Equal(("🔽 Going off: Player 10", "60' for Player 12 · Home - Away"), To(off));
    }

    [Fact]
    public async Task A_substitution_only_the_line_up_shows_is_told_once_even_if_its_entry_follows()
    {
        var match = await PlayingAsync();
        Follow("12");
        await RunAsync();
        var lineups = Lineups(["10", "11", "20"], ["12"]);
        var came = lineups.Home with { Bench = [.. lineups.Home.Bench.Select(player => player with { CameOnAt = "60'" })] };
        _provider.Returns(Detail(match, lineups with { Home = came }));
        await RunAsync(rounds: 2);
        Assert.Equal(["🔼 Coming on: Player 12"], Titles);

        Events(match, new MatchEvent(MatchEventType.Substitution, "60'", TeamSide.Home, "Player 12", "Player 10", Id: "s1", PlayerId: "12", RelatedPlayerId: "10"));
        await RunAsync(rounds: 2);
        Assert.Single(_sender.Sent);
    }

    // Which matches, and when

    [Fact]
    public async Task A_player_missing_from_the_squads_is_found_in_the_line_up()
    {
        // Bought yesterday, or called up by a national team: no squad has them yet.
        var match = Playing(TestData.Match(MatchStatus.Scheduled, Now.AddMinutes(1)));
        _provider.Returns(Squad("1", "11"));
        _provider.Returns(Squad("2", "20"));
        var follower = Follow("10");
        await RunAsync();
        Assert.Empty(_provider.DetailRequests);

        _time.Advance(TimeSpan.FromMinutes(1));
        match = Playing(match with { Status = MatchStatus.Live, Clock = "1'", Score = new Score(0, 0) });
        _provider.Returns(Detail(match, Lineups(["10", "11"], [])));
        await RunAsync(rounds: 2);
        Assert.Equal("📋 Player 10 starts", To(follower).Title);

        Score(match, Goal("g1", "10", null));
        await RunAsync(rounds: 2);
        Assert.Equal("Home [1] - 0 Away", To(follower).Title);
        Assert.Equal(2, _sender.Sent.Count);
    }

    [Fact]
    public async Task A_match_only_followed_for_its_players_is_looked_at_less_often_but_at_once_when_the_score_changes()
    {
        var match = await PlayingAsync();
        Follow("10");
        await RunAsync();
        await RunAsync();
        var before = _provider.DetailRequests.Count;

        await RunAsync(rounds: 8);
        Assert.InRange(_provider.DetailRequests.Count - before, 3, 5);

        before = _provider.DetailRequests.Count;
        Score(match, Goal("g1", "10", null));
        await RunAsync();
        Assert.Equal(before + 1, _provider.DetailRequests.Count);
        Assert.Equal(["Home [1] - 0 Away"], Titles);
    }

    [Fact]
    public async Task Many_kick_offs_at_once_are_looked_up_a_few_at_a_time()
    {
        Playing([.. Enumerable.Range(0, 10).Select(_ => InPlay())]);
        Follow("10");

        await RunAsync();
        Assert.Equal(MatchNotifier.MaxPlayerLooksPerRound, _provider.DetailRequests.Count);

        await RunAsync(rounds: 2);
        Assert.Equal(10, _provider.DetailRequests.Count);
        // Without line-ups each is looked at a few times more, and then left alone.
        await RunAsync(rounds: 4 * 60);
        Assert.InRange(_provider.DetailRequests.Count, 20, 80);
        var settled = _provider.DetailRequests.Count;
        await RunAsync(rounds: 40);
        Assert.Equal(settled, _provider.DetailRequests.Count);
    }

    [Fact]
    public async Task After_a_restart_only_what_happens_from_then_on_is_told()
    {
        var match = await PlayingAsync();
        Follow(["10", "11", "12"]);
        Goal_card_and_substitution(match);
        _time.Advance(TimeSpan.FromMinutes(1));
        _notifier = Started();
        await RunAsync(rounds: 3);
        Assert.Empty(_sender.Sent);

        Score(match, Goal("g1", "10", null), Goal("g2", "11", null) with { Clock = "70'" });
        await RunAsync(rounds: 3);
        Assert.Equal(["Home [2] - 0 Away"], Titles);

        // And a goal from before it that is taken back is.
        Score(match, Goal("g2", "11", null) with { Clock = "70'" });
        await RunAsync(rounds: 3);
        Assert.Equal(["Home [2] - 0 Away", "Home 1 - 0 Away"], Titles);
    }

    [Fact]
    public async Task What_happened_while_nobody_was_interested_is_no_news_to_somebody_who_is_now()
    {
        var match = await PlayingAsync();
        var first = await FollowAsync("10");
        await RunAsync(rounds: 2);
        await _subscribers.RemoveAsync(first.Id, first.Secret);
        await RunAsync();
        Score(match, Goal("g1", "10", null));
        await RunAsync(rounds: 2);

        var late = Follow("10");
        await RunAsync(rounds: 3);
        Assert.Empty(_sender.Sent);

        Score(match, Goal("g1", "10", null), Goal("g2", "10", null) with { Clock = "70'" });
        await RunAsync(rounds: 3);
        Assert.Single(_sender.Sent);
        Assert.Equal("Home [2] - 0 Away", To(late).Title);
    }

    [Fact]
    public async Task A_muted_match_is_silent_about_its_players_too()
    {
        var match = await PlayingAsync();
        Follow(["10", "12"], teamIds: ["1"], mutedMatchIds: [match.Id]);

        Goal_card_and_substitution(match);
        await RunAsync(rounds: 3);

        Assert.Empty(_sender.Sent);
    }

    [Fact]
    public async Task A_phone_that_could_not_be_reached_is_tried_again_and_one_that_is_gone_is_forgotten()
    {
        var match = await PlayingAsync();
        Follow("10");
        await RunAsync();
        Score(match, Goal("g1", "10", null));

        _sender.Outcome = PushOutcome.Failed;
        await RunAsync();
        // Whoever follows only players isn't looked at in every round.
        _time.Advance(MatchNotifier.PlayerRhythm);
        _sender.Outcome = PushOutcome.Gone;
        await RunAsync();
        Assert.Equal(2, _sender.Sent.Count);

        Assert.True(_subscribers.IsEmpty);
    }

    private IEnumerable<string> Titles => _sender.Sent.Select(sent => sent.Notification.Title);

    private void Goal_card_and_substitution(Match match) => Score(match,
        Goal("g1", "10", "11"),
        Card(MatchEventType.YellowCard, "10", "c1"),
        new MatchEvent(MatchEventType.Substitution, "60'", TeamSide.Home, "Player 12", "Player 10", Id: "s1", PlayerId: "12", RelatedPlayerId: "10"));

    /// <summary>The last notification to one browser.</summary>
    private (string Title, string Body) To(string endpoint)
    {
        var (_, notification) = _sender.Sent.Last(sent => sent.Subscriber.Endpoint == endpoint);
        return (notification.Title, notification.Body);
    }

    private async Task RunAsync(int rounds = 1)
    {
        for (var i = 0; i < rounds; i++)
        {
            await _notifier.RunAsync(CancellationToken.None);
            _time.Advance(Round);
        }
    }

    private MatchNotifier Started()
    {
        var followed = TestOptions.Leagues("tur.1");
        var gate = new OnDemandFetchGate();
        var misses = new ProviderMisses(_time);
        return new MatchNotifier(
            _subscribers, new NotificationLog(), _sender, _store,
            new MatchDetailService(_provider, _store, gate, misses, followed,
                new StaticOptionsMonitor<PollingOptions>(TestOptions.Polling()), _time, NullLogger<MatchDetailService>.Instance),
            new LeagueInfoService(_provider, _store, gate, misses, followed, _time, NullLogger<LeagueInfoService>.Instance),
            followed, _time, NullLogger<MatchNotifier>.Instance);
    }

    /// <summary>A match under way for a quarter of an hour in which nothing has happened: 10 and 11 against 20, and 12 on the bench.</summary>
    private async Task<Match> PlayingAsync()
    {
        var match = Playing(InPlay());
        _provider.Returns(Detail(match, Lineups(["10", "11", "20"], ["12"])));
        var watcher = await FollowAsync("10");
        await _notifier.RunAsync(CancellationToken.None);
        await _subscribers.RemoveAsync(watcher.Id, watcher.Secret);
        Assert.Empty(_sender.Sent);
        return match;
    }

    private static Match InPlay() => TestData.Match(MatchStatus.Live, Now.AddMinutes(-15), score: new Score(0, 0)) with { Clock = "15'" };

    private Match Playing(params Match[] matches)
    {
        _store.SetAsync(new ScoreboardSnapshot(TestData.Scoreboard("tur.1", Today, matches), _time.GetUtcNow()));
        return matches[0];
    }

    /// <summary>The match as it is with these events and no others, on the scoreboard and in detail.</summary>
    private void Score(Match match, params MatchEvent[] events)
    {
        var goals = events.Count(e => e.Type is MatchEventType.Goal or MatchEventType.PenaltyGoal or MatchEventType.OwnGoal);
        Playing(match = match with { Score = new Score(goals, 0) });
        _provider.Returns(Detail(match, Lineups(["10", "11", "20"], ["12"]), events));
    }

    private void Events(Match match, params MatchEvent[] events) => Score(match, events);

    private static MatchDetail Detail(Match match, MatchLineups lineups, params MatchEvent[] events) => new(match, events, [], lineups);

    private static MatchEvent Goal(string id, string playerId, string? assisterId) => new(
        MatchEventType.Goal, "2'", TeamSide.Home, $"Player {playerId}", assisterId is null ? null : $"Player {assisterId}",
        Id: id, PlayerId: playerId, RelatedPlayerId: assisterId);

    private static MatchEvent Card(MatchEventType type, string playerId, string id) =>
        new(type, "20'", TeamSide.Home, $"Player {playerId}", null, Id: id, PlayerId: playerId);

    /// <summary>Ids from 20 on play for the away team.</summary>
    private static MatchLineups Lineups(string[] starting, string[] bench)
    {
        TeamLineup Team(Func<string, bool> isTheirs) => new("4-4-2", null, [[.. starting.Where(isTheirs).Select(Player)]], [.. bench.Where(isTheirs).Select(Player)]);
        return new MatchLineups(Team(id => int.Parse(id) < 20), Team(id => int.Parse(id) >= 20));
    }

    private static LineupPlayer Player(string id) => new(
        id, $"Player {id}", $"P. {id}", null, null, null, null, new PlayerMatchStats(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));

    private static Squad Squad(string teamId, params string[] playerIds) =>
        new("tur.1", teamId, $"Team {teamId}", [.. playerIds.Select(id => new SquadPlayer(id, $"Player {id}", null, null, null, null))]);

    private string Follow(string playerId, string language = "en", string[]? teamIds = null) => Follow([playerId], language, teamIds);

    private string Follow(string[] playerIds, string language = "en", string[]? teamIds = null, string[]? matchIds = null, string[]? mutedMatchIds = null) =>
        Follow(playerIds.ToDictionary(id => id, _ => PlayerAlerts.All), language, teamIds, matchIds, mutedMatchIds);

    private string FollowTeam(string teamId) => Follow(Array.Empty<string>(), teamIds: [teamId]);

    /// <returns>The browser's address.</returns>
    private string Follow(
        Dictionary<string, PlayerAlerts> players, string language = "en", string[]? teamIds = null, string[]? matchIds = null, string[]? mutedMatchIds = null)
    {
        var browser = Browser(players, language, teamIds, matchIds, mutedMatchIds);
        // The fake store answers at once, so there is nothing to wait for.
        _subscribers.RegisterAsync(browser).GetAwaiter().GetResult();
        return browser.Endpoint;
    }

    private Task<PushRegistration> FollowAsync(string playerId) =>
        _subscribers.RegisterAsync(Browser(new() { [playerId] = PlayerAlerts.All }, "en", null, null, null));

    private PushSubscriber Browser(Dictionary<string, PlayerAlerts> players, string language, string[]? teamIds, string[]? matchIds, string[]? mutedMatchIds) => new(
        $"https://fcm.googleapis.com/fcm/send/{++_browsers}", "p256dh", "auth", language,
        new HashSet<string>(teamIds ?? []), new HashSet<string>(matchIds ?? []), KickoffReminder: false, LineupAlerts: true,
        MutedMatchIds: new HashSet<string>(mutedMatchIds ?? []))
    {
        Players = players,
    };
}

internal sealed class RecordingPushSender : IPushSender
{
    public List<(PushSubscriber Subscriber, PushNotification Notification)> Sent { get; } = [];

    public PushOutcome Outcome { get; set; } = PushOutcome.Sent;

    public string PublicKey => "key";

    public Task<PushOutcome> SendAsync(PushSubscriber subscriber, PushNotification notification, CancellationToken cancellationToken = default)
    {
        lock (Sent)
        {
            Sent.Add((subscriber, notification));
        }

        return Task.FromResult(Outcome);
    }
}
