using System.Net;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Infrastructure.Tests;

public sealed class MatchDetailEnricherTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 20, 18, 0, 0, TimeSpan.Zero));
    private readonly FakeLoader _loader = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 100 });
    private readonly MatchDetailEnricher _enricher;

    public MatchDetailEnricherTests() => _enricher = new MatchDetailEnricher(_loader, _cache, _time, NullLogger<MatchDetailEnricher>.Instance);

    public void Dispose()
    {
        _enricher.Dispose();
        _cache.Dispose();
    }

    [Fact]
    public async Task Opening_a_page_waits_for_photos_and_statistics_and_keeps_the_matchs_own_counts()
    {
        _loader.Give(Extras("a.png", passes: 40, goals: 0));

        var player = Striker(await _enricher.EnrichAsync(Detail(MatchStatus.Live, goals: 2)));

        Assert.Equal("a.png", player.PhotoUrl);
        Assert.Equal(40, player.Stats.TotalPasses);
        Assert.Equal(2, player.Stats.Goals);
    }

    [Fact]
    public async Task The_live_push_never_waits()
    {
        var detail = Detail(MatchStatus.Live);

        // The loader is still at it.
        Assert.Null(Striker(_enricher.AddKnown(detail)).PhotoUrl);
        Assert.Null(Striker(_enricher.AddKnown(detail)).PhotoUrl);

        _loader.Give(Extras("a.png", passes: 40));
        await UntilAsync(() => Striker(_enricher.AddKnown(detail)).PhotoUrl == "a.png");
        Assert.Equal(1, _loader.Loads);
    }

    [Fact]
    public async Task A_page_opened_while_a_site_hangs_is_served_without_the_extras()
    {
        var opening = _enricher.EnrichAsync(Detail(MatchStatus.Live));
        Assert.False(opening.IsCompleted);

        _time.Advance(MatchDetailEnricher.MaxWait);

        Assert.Null(Striker(await opening).PhotoUrl);
    }

    [Fact]
    public async Task A_match_in_play_is_loaded_once_a_minute_however_often_it_is_pushed()
    {
        _loader.Give(Extras("a.png", passes: 40));
        var detail = Detail(MatchStatus.Live);
        await _enricher.EnrichAsync(detail);

        for (var i = 0; i < 11; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            _enricher.AddKnown(detail);
        }

        Assert.Equal(1, _loader.Loads);

        // What one load doesn't bring is kept from the last.
        _loader.Give(Extras(null, passes: 55));
        _time.Advance(TimeSpan.FromSeconds(5));
        await UntilAsync(() => Striker(_enricher.AddKnown(detail)).Stats.TotalPasses == 55);
        Assert.Equal("a.png", Striker(_enricher.AddKnown(detail)).PhotoUrl);
        Assert.Equal(2, _loader.Loads);
    }

    [Fact]
    public async Task A_finished_match_doesnt_show_the_numbers_of_when_it_was_in_play()
    {
        _loader.Give(Extras("a.png", passes: 40));
        await _enricher.EnrichAsync(Detail(MatchStatus.Live));

        _loader.Give(Extras("a.png", passes: 70));

        Assert.Equal(70, Striker(await _enricher.EnrichAsync(Detail(MatchStatus.Finished))).Stats.TotalPasses);
    }

    [Fact]
    public async Task A_failed_load_is_tried_again_after_a_while()
    {
        _loader.Fail();
        Assert.Null(Striker(await _enricher.EnrichAsync(Detail(MatchStatus.Finished))).PhotoUrl);

        _loader.Give(Extras("a.png", passes: 70));
        await _enricher.EnrichAsync(Detail(MatchStatus.Finished));
        Assert.Equal(1, _loader.Loads);

        _time.Advance(MatchDetailEnricher.RetryAfter);
        await _enricher.EnrichAsync(Detail(MatchStatus.Finished));
        await UntilAsync(() => Striker(_enricher.AddKnown(Detail(MatchStatus.Finished))).PhotoUrl == "a.png");
    }

    /// <summary>Found in December 2026: 8 of 30 players' statistics were taken for all, for six hours.</summary>
    [Fact]
    public async Task Statistics_of_only_some_players_are_not_taken_for_all_there_are()
    {
        var detail = Detail(MatchStatus.Finished, others: 9);
        _loader.Give(Extras("a.png", passes: 70));
        await _enricher.EnrichAsync(detail);
        Assert.True(_enricher.IsLoading(detail));

        _loader.Give(Extras("a.png", passes: 71, others: 9));
        _time.Advance(MatchDetailEnricher.RetryAfter);
        await _enricher.EnrichAsync(detail);
        await UntilAsync(() => Striker(_enricher.AddKnown(detail)).Stats.TotalPasses == 71);
        Assert.False(_enricher.IsLoading(detail));
        Assert.Equal(2, _loader.Loads);
    }

    /// <summary>Found in December 2026: with many matches opened in one minute, the last ones were told that nobody counts there.</summary>
    [Fact]
    public async Task A_minute_without_room_is_no_failure_and_soon_over()
    {
        var detail = Detail(MatchStatus.Finished, others: 9);
        _loader.Give(new MatchExtras(new Dictionary<string, string> { ["9"] = "a.png" }, new Dictionary<string, PlayerMatchStats>(), null, null, IsPostponed: true));
        for (var turn = 1; turn <= 5; turn++)
        {
            Assert.Equal("a.png", Striker(await _enricher.EnrichAsync(detail)).PhotoUrl);
            await UntilAsync(() => _loader.Loads == turn);
            Assert.True(_enricher.IsLoading(detail));
            _time.Advance(MatchDetailEnricher.PostponedFor);
        }

        // Whoever asks when there is room again gets them at once.
        _loader.Give(Extras("a.png", passes: 71, others: 9));
        Assert.Equal(71, Striker(await _enricher.EnrichAsync(detail)).Stats.TotalPasses);
        Assert.False(_enricher.IsLoading(detail));
    }

    [Fact]
    public async Task A_match_that_never_has_statistics_is_tried_less_and_less_often()
    {
        var detail = Detail(MatchStatus.Finished, others: 9);
        Assert.True(_enricher.IsLoading(detail));
        _loader.Give(Extras("a.png", passes: 70));
        for (var minute = 0; minute < 60; minute++)
        {
            await _enricher.EnrichAsync(detail);
            await Task.Delay(2);
            _time.Advance(TimeSpan.FromMinutes(1));
        }

        // At 0, 2, 6, 14 and 30 minutes; nobody is told to wait any more.
        Assert.InRange(_loader.Loads, 4, 6);
        Assert.False(_enricher.IsLoading(detail));
    }

    [Fact]
    public async Task Until_a_match_has_settled_its_numbers_are_looked_at_again()
    {
        var detail = Detail(MatchStatus.Finished);
        _loader.Give(Extras("a.png", passes: 70));
        await _enricher.EnrichAsync(detail);
        _time.Advance(MatchDetailEnricher.SettlingRefreshAfter);
        await _enricher.EnrichAsync(detail);
        await UntilAsync(() => _loader.Loads == 2);

        // Loaded four hours after the kickoff: from here on it is good for long.
        _time.Advance(TimeSpan.FromHours(3));
        await _enricher.EnrichAsync(detail);
        await UntilAsync(() => _loader.Loads == 3);
        _time.Advance(TimeSpan.FromHours(5));
        await _enricher.EnrichAsync(detail);
        await Task.Delay(20);
        Assert.Equal(3, _loader.Loads);
    }

    /// <summary>Goal notifications wait for this call: it must stay one request, to ESPN.</summary>
    [Fact]
    public async Task Loading_a_match_for_scores_and_notifications_is_a_single_request()
    {
        var hosts = new List<string>();
        var summary = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "summary-tur1-lineups.json"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Espn:BaseUrl"] = "https://site.api.espn.com/apis/site/v2/sports/soccer/",
        }).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<TimeProvider>(_time).AddInfrastructure(configuration, isProduction: false);
        // In place of the network, under everything the app put on top of it.
        services.PostConfigureAll<HttpClientFactoryOptions>(options =>
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = new Recorder(hosts, summary)));
        await using var provider = services.BuildServiceProvider();

        var detail = await provider.GetRequiredService<IFootballDataProvider>().GetMatchDetailAsync("tur.1", "1");

        Assert.NotNull(detail?.Lineups);
        Assert.Equal(["site.api.espn.com"], hosts);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private static LineupPlayer Striker(MatchDetail detail) => detail.Lineups!.Home.Rows[0][0];

    private static PlayerMatchStats Stats(int goals, int? passes = null) => new(goals, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, TotalPasses: passes);

    private static MatchExtras Extras(string? photo, int passes, int goals = 0, int others = 0) => new(
        photo is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["9"] = photo },
        Enumerable.Range(1, others).Select(n => $"o{n}").Append("9").ToDictionary(id => id, _ => Stats(goals, passes)),
        null,
        null);

    /// <param name="others">How many more than the striker have played.</param>
    private static MatchDetail Detail(MatchStatus status, int goals = 0, int others = 0) => new(
        new Match("1", "tur.1", new DateTimeOffset(2026, 12, 20, 17, 0, 0, TimeSpan.Zero), status, null,
            new Team("432", "Galatasaray", "Galatasaray", null), new Team("436", "Fenerbahce", "Fenerbahce", null), new Score(goals, 0)),
        [],
        [],
        new MatchLineups(
            new TeamLineup("4-4-2", null, [[new LineupPlayer("9", "Striker", "Striker", "9", PlayerPosition.Forward, null, null, Stats(goals), MinutesPlayed: 60)]], []),
            new TeamLineup("4-4-2", null, [[.. Enumerable.Range(1, others).Select(n => new LineupPlayer($"o{n}", "x", "x", null, PlayerPosition.Defender, null, null, Stats(0), MinutesPlayed: 60))]], [])));

    private sealed class FakeLoader : IMatchExtrasLoader
    {
        private TaskCompletionSource<MatchExtras> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _loads;

        public int Loads => _loads;

        public void Give(MatchExtras extras)
        {
            if (!_answer.TrySetResult(extras))
            {
                _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _answer.SetResult(extras);
            }
        }

        public void Fail() => _answer.SetException(new HttpRequestException("down"));

        public Task<MatchExtras> LoadAsync(MatchDetail detail, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _loads);
            return _answer.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class Recorder(List<string> hosts, string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            hosts.Add(request.RequestUri!.Host);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
        }
    }
}
