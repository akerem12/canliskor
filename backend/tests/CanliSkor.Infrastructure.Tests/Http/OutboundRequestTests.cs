using System.Net;
using System.Text.Json;
using CanliSkor.Core;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Polling;
using CanliSkor.Infrastructure.ApiFootball;
using CanliSkor.Infrastructure.Espn;
using CanliSkor.Infrastructure.F1Db;
using CanliSkor.Infrastructure.Http;
using CanliSkor.Infrastructure.Jolpica;
using CanliSkor.Infrastructure.Portraits;
using CanliSkor.Infrastructure.Push;
using CanliSkor.Infrastructure.Transfermarkt;
using CanliSkor.Infrastructure.Wikipedia;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Infrastructure.Tests.Http;

/// <summary>Where the server's own requests may go, and how many there may be. Nothing here touches the network.</summary>
public class OutboundRequestTests
{
    [Theory]
    [InlineData("https://api.example.org/x", true)]
    [InlineData("https://API.EXAMPLE.ORG/x", true)]
    [InlineData("https://files.example.com/x", true)]
    [InlineData("http://api.example.org/x", false)]
    [InlineData("https://api.example.org:8443/x", false)]
    [InlineData("https://user@api.example.org/x", false)]
    [InlineData("https://api.example.org.attacker.test/x", false)]
    [InlineData("https://attacker.test/api.example.org", false)]
    [InlineData("https://example.com/x", false)]
    [InlineData("https://notexample.com/x", false)]
    [InlineData("https://127.0.0.1/x", false)]
    [InlineData("https://169.254.169.254/latest/meta-data", false)]
    [InlineData("https://[::1]/x", false)]
    [InlineData("file:///etc/passwd", false)]
    public void Only_named_hosts_by_https_on_the_usual_port_are_allowed(string url, bool allowed) =>
        Assert.Equal(allowed, new AllowedHosts("api.example.org", ".example.com").Allow(new Uri(url)));

    [Fact]
    public async Task An_address_that_is_not_allowed_is_never_called_and_never_named()
    {
        var site = new FakeSite(_ => new HttpResponseMessage(HttpStatusCode.OK));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Client(site).GetAsync("https://169.254.169.254/latest?key=secret"));

        Assert.Empty(site.Calls);
        Assert.DoesNotContain("secret", error.ToString());
    }

    [Fact]
    public async Task A_redirect_is_followed_among_the_allowed_hosts_only()
    {
        var site = new FakeSite(request => request.RequestUri!.AbsolutePath switch
        {
            "/moved" => Redirect("https://files.example.com/here"),
            "/relative" => Redirect("/here"),
            "/inside" => Redirect("http://169.254.169.254/latest"),
            "/downgrade" => Redirect("http://api.example.org/here"),
            "/around" => Redirect("/around"),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("found") },
        });
        var client = Client(site);
        client.DefaultRequestHeaders.Add("Authorization", "Bearer secret");
        client.DefaultRequestHeaders.Add("X-Kept", "yes");

        Assert.Equal("found", await client.GetStringAsync("https://api.example.org/moved"));
        Assert.Equal("found", await client.GetStringAsync("https://api.example.org/relative"));
        var redirected = site.Calls.Where(call => call.Url.EndsWith("/here", StringComparison.Ordinal)).ToList();
        Assert.Equal(["https://files.example.com/here", "https://api.example.org/here"], redirected.Select(call => call.Url));
        Assert.All(redirected, call => Assert.Equal((false, true), (call.HasAuthorization, call.HasKept)));

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://api.example.org/inside"));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://api.example.org/downgrade"));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://api.example.org/around"));
        Assert.All(site.Calls, call => Assert.StartsWith("https://", call.Url));
        Assert.Equal(6, site.Calls.Count(call => call.Url.EndsWith("/around", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task What_is_posted_is_not_sent_on_to_another_address()
    {
        var site = new FakeSite(_ => Redirect("https://files.example.com/here"));

        using var response = await Client(site).PostAsync("https://api.example.org/moved", new StringContent("a push message"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Single(site.Calls);
    }

    /// <summary>Every client the app registers, through the app's own registration.</summary>
    [Theory]
    [InlineData(nameof(EspnFootballDataProvider), "https://site.api.espn.com/x")]
    [InlineData(nameof(EspnFootballDataProvider), "https://sports.core.api.espn.com/x")]
    [InlineData(EspnPlayerStatsClient.HttpClientName, "https://sports.core.api.espn.com/x")]
    [InlineData(TransfermarktEnrichmentService.ApiClientName, "https://tmapi-alpha.transfermarkt.technology/x")]
    [InlineData(TransfermarktEnrichmentService.WebClientName, "https://www.transfermarkt.com/x")]
    [InlineData(PlayerPortraitService.EaClientName, "https://drop-api.ea.com/x")]
    [InlineData(PlayerPortraitService.SportsDbClientName, "https://www.thesportsdb.com/x")]
    [InlineData(PlayerPortraitService.FotMobSearchClientName, "https://apigw.fotmob.com/x")]
    [InlineData(nameof(WebPushSender), "https://web.push.apple.com/x")]
    [InlineData(nameof(WebPushSender), "https://fcm.googleapis.com/x")]
    [InlineData(nameof(WebPushSender), "https://updates.push.services.mozilla.com/x")]
    [InlineData(nameof(WebPushSender), "https://wns2-am3p.notify.windows.com/x")]
    [InlineData(FirebaseAccessTokens.HttpClientName, "https://oauth2.googleapis.com/x")]
    [InlineData(nameof(FcmPushSender), "https://fcm.googleapis.com/x")]
    [InlineData(JolpicaFormula1DataProvider.HttpClientName, "https://api.jolpi.ca/x")]
    [InlineData(F1DbCareerProvider.HttpClientName, "https://github.com/x")]
    [InlineData(F1DbCareerProvider.HttpClientName, "https://release-assets.githubusercontent.com/x")]
    [InlineData(WikipediaPictureProvider.HttpClientName, "https://en.wikipedia.org/x")]
    [InlineData(ApiFootballClient.HttpClientName, "https://v3.football.api-sports.io/x")]
    public async Task Every_client_reaches_its_own_provider_and_nobody_else(string name, string own)
    {
        var site = new FakeSite(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        await using var services = Services(site, WithRatings);
        var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(name);

        using var response = await client.GetAsync(own);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.InRange(client.MaxResponseContentBufferSize, 1, 50 * 1024 * 1024);

        // ESPN's client tries again a few times, seconds apart; there is no need to wait for all of them.
        using var patience = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync("https://169.254.169.254/latest", patience.Token));
        using var morePatience = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync(own.Replace("https://", "http://", StringComparison.Ordinal), morePatience.Token));
        Assert.All(site.Calls, call => Assert.Equal(own, call.Url));
    }

    [Fact]
    public async Task The_real_connections_ask_for_compression_and_do_not_follow_redirects_by_themselves()
    {
        await using var services = Services(site: null, WithRatings);
        var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<HttpClientFactoryOptions>>();
        var names = new[]
        {
            nameof(EspnFootballDataProvider), EspnPlayerStatsClient.HttpClientName, TransfermarktEnrichmentService.ApiClientName,
            TransfermarktEnrichmentService.WebClientName, PlayerPortraitService.EaClientName, PlayerPortraitService.SportsDbClientName,
            PlayerPortraitService.FotMobSearchClientName, nameof(WebPushSender), FirebaseAccessTokens.HttpClientName, nameof(FcmPushSender),
            JolpicaFormula1DataProvider.HttpClientName, F1DbCareerProvider.HttpClientName, WikipediaPictureProvider.HttpClientName,
            ApiFootballClient.HttpClientName,
        };

        foreach (var name in names)
        {
            var builder = new CapturingBuilder(services);
            foreach (var action in options.Get(name).HttpMessageHandlerBuilderActions)
            {
                action(builder);
            }

            var connection = Assert.IsType<SocketsHttpHandler>(builder.PrimaryHandler);
            Assert.False(connection.AllowAutoRedirect, name);
            // A scoreboard is a tenth of its size compressed, and only comes so if it is asked for.
            Assert.Equal(DecompressionMethods.All, connection.AutomaticDecompression);
            Assert.IsType<AllowedHostsHandler>(builder.AdditionalHandlers[^1]);
        }
    }

    // Addresses out of ESPN's answers

    [Theory]
    [InlineData("http://sports.core.api.espn.com/v2/sports/soccer/athletes/1?lang=en", "https://sports.core.api.espn.com/v2/sports/soccer/athletes/1?lang=en")]
    [InlineData("https://sports.core.api.espn.com/v2/x", "https://sports.core.api.espn.com/v2/x")]
    [InlineData("http://169.254.169.254/athletes/1", null)]
    [InlineData("https://sports.core.api.espn.com.attacker.test/athletes/1", null)]
    [InlineData("https://sports.core.api.espn.com@attacker.test/athletes/1", null)]
    [InlineData("http://sports.core.api.espn.com:8080/athletes/1", null)]
    [InlineData("//sports.core.api.espn.com/athletes/1", null)]
    [InlineData("athletes/1", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_references_to_espns_own_api_are_followed(string? reference, string? followed) =>
        Assert.Equal(followed, EspnRef.Follow(reference));

    [Fact]
    public void A_leader_with_a_foreign_reference_is_left_out()
    {
        using var json = JsonDocument.Parse("""
            {"categories":[{"name":"goalsLeaders","leaders":[
              {"value":9,"displayValue":"Matches: 9, Goals: 9","athlete":{"$ref":"http://attacker.test/athletes/1"},"team":{"$ref":"http://sports.core.api.espn.com/v2/teams/2"}},
              {"value":8,"displayValue":"Matches: 9, Goals: 8","athlete":{"$ref":"http://sports.core.api.espn.com/v2/athletes/3"},"team":{"$ref":"http://attacker.test/teams/4"}}
            ]}]}
            """);

        var (scorers, _) = EspnLeadersMapper.ExtractRawLeaders(json.RootElement);

        Assert.DoesNotContain(scorers, s => s.PlayerId == "1");
        Assert.All(scorers, s => Assert.True(s.TeamUrl is null || s.TeamUrl.StartsWith("https://sports.core.api.espn.com/", StringComparison.Ordinal)));
    }

    // Budgets

    [Fact]
    public void Visitors_cannot_use_up_what_the_live_scores_need()
    {
        var time = new FakeTimeProvider();
        var budget = new RequestBudget(time, perMinute: 3, livePerMinute: 2);

        Assert.Equal(3, Enumerable.Range(0, 10).Count(_ => budget.TryTake()));
        using (LiveWork.Begin())
        {
            Assert.Equal(2, Enumerable.Range(0, 10).Count(_ => budget.TryTake()));
        }

        Assert.False(budget.TryTake());
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(3, Enumerable.Range(0, 10).Count(_ => budget.TryTake()));
    }

    [Fact]
    public void Work_that_needs_several_requests_gets_all_of_them_or_none()
    {
        var budget = new RequestBudget(new FakeTimeProvider(), perMinute: 5);

        Assert.True(budget.TryTake(3));
        Assert.False(budget.TryTake(3));
        Assert.True(budget.TryTake(2));
        Assert.False(budget.TryTake());
    }

    [Fact]
    public async Task A_matchs_players_are_all_asked_for_or_none_of_them()
    {
        var site = new FakeSite(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        await using var services = Services(site);
        var players = services.GetRequiredService<EspnPlayerStatsClient>();
        LineupPlayer[] eleven = [.. Enumerable.Range(1, 11).Select(n => new LineupPlayer($"{n}", "x", "x", null, PlayerPosition.Defender, null, null, new PlayerMatchStats(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)))];
        var match = new Match("1", "tur.1", DateTimeOffset.UnixEpoch, MatchStatus.Finished, null, new Team("1", "a", "a", null), new Team("2", "b", "b", null), null);
        var detail = new MatchDetail(match, [], [], new MatchLineups(new TeamLineup("", null, [eleven], []), new TeamLineup("", null, [eleven], [])));

        // 400 a minute: 18 matches of 22 players, each request counted once.
        var answers = new List<bool>();
        for (var i = 0; i < 20; i++)
        {
            answers.Add(await players.GetAsync(detail, CancellationToken.None) is not null);
        }

        Assert.Equal([.. Enumerable.Repeat(true, 18), false, false], answers);
        Assert.Equal(18 * 22, site.Calls.Count);
    }

    [Fact]
    public async Task Live_work_is_marked_in_the_calls_made_from_it_and_nowhere_else()
    {
        Assert.False(LiveWork.IsCurrent);
        using (LiveWork.Begin())
        {
            await Task.Yield();
            Assert.True(await Task.Run(() => LiveWork.IsCurrent));
        }

        Assert.False(LiveWork.IsCurrent);
    }

    [Fact]
    public async Task What_is_over_the_budget_is_not_sent()
    {
        var site = new FakeSite(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        await using var services = Services(site);
        var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(PlayerPortraitService.SportsDbClientName);

        var refused = 0;
        for (var i = 0; i < 40; i++)
        {
            try
            {
                using var response = await client.GetAsync("searchplayers.php?p=x");
            }
            catch (HttpRequestException)
            {
                refused++;
            }
        }

        // The free key is good for 30 a minute.
        Assert.Equal((25, 15), (site.Calls.Count, refused));
        Assert.All(site.Calls, call => Assert.Equal("https://www.thesportsdb.com/api/v1/json/123/searchplayers.php?p=x", call.Url));
    }

    [Fact]
    public async Task Pages_that_fail_do_not_cut_off_the_live_scores()
    {
        var site = new FakeSite(request => new HttpResponseMessage(
            request.RequestUri!.AbsolutePath == "/live" ? HttpStatusCode.OK : HttpStatusCode.NotImplemented));
        await using var services = Services(site);
        var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(EspnFootballDataProvider));

        // Enough failures to open the visitors' circuit (over 10% of at least 100 in half a minute).
        site.Answer = request => request.RequestUri!.AbsolutePath == "/live"
            ? new HttpResponseMessage(HttpStatusCode.OK)
            : throw new HttpRequestException("down");
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var failures = await Task.WhenAll(Enumerable.Range(0, 150).Select(async _ =>
        {
            try
            {
                using var response = await client.GetAsync("https://site.api.espn.com/page", patience.Token);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }));
        Assert.Contains(failures, ex => ex is Polly.CircuitBreaker.BrokenCircuitException);

        using (LiveWork.Begin())
        {
            using var live = await client.GetAsync("https://site.api.espn.com/live");
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Whoever_turns_us_away_is_not_asked_the_same_again_at_once(HttpStatusCode status)
    {
        var site = new FakeSite(_ => new HttpResponseMessage(status));
        await using var services = Services(site);
        var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(EspnFootballDataProvider));

        using (LiveWork.Begin())
        {
            using var response = await client.GetAsync("https://site.api.espn.com/live");
            Assert.Equal(status, response.StatusCode);
        }

        Assert.Single(site.Calls);
    }

    [Theory]
    [InlineData(PlayerPortraitService.SportsDbClientName, "https://www.thesportsdb.com/api/v1/json/very-secret/x")]
    [InlineData(nameof(WebPushSender), "https://web.push.apple.com/very-secret")]
    [InlineData(TransfermarktEnrichmentService.WebClientName, "https://www.transfermarkt.com/very-secret")]
    public async Task No_address_reaches_the_log_not_even_along_with_something_else(string name, string url)
    {
        var log = new EverythingLogger();
        await using var services = Services(new FakeSite(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)), log);
        var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(name);

        // Often enough for Transfermarkt to be given a rest, which is logged in the middle of a request.
        for (var i = 0; i < 6; i++)
        {
            try
            {
                using var response = await client.GetAsync(url);
            }
            catch (HttpRequestException)
            {
                // Not asked any more.
            }
        }

        Assert.Equal(name == TransfermarktEnrichmentService.WebClientName, log.Lines.Count > 0);
        Assert.DoesNotContain(log.Lines, line => line.Contains("very-secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_key_of_ones_own_for_thesportsdb_comes_from_the_settings()
    {
        var site = new FakeSite(_ => new HttpResponseMessage(HttpStatusCode.OK));
        await using var services = Services(site, ("Portraits:SportsDbApiKey", "my/key"));

        using var response = await services.GetRequiredService<IHttpClientFactory>().CreateClient(PlayerPortraitService.SportsDbClientName).GetAsync("x.php");

        Assert.Equal("https://www.thesportsdb.com/api/v1/json/my%2Fkey/x.php", Assert.Single(site.Calls).Url);
    }

    /// <summary>API-Football's client only exists with these. The key is nobody's.</summary>
    private static readonly (string, string)[] WithRatings =
        [("ApiFootball:Enabled", "true"), ("ApiFootball:Leagues:0", "tur.1"), (ApiFootballOptions.KeySettingName, ApiFootball.RatingsApp.Key)];

    private static HttpClient Client(FakeSite site) =>
        new(new AllowedHostsHandler(new AllowedHosts("api.example.org", ".example.com"), maxRedirects: 5) { InnerHandler = site });

    private static HttpResponseMessage Redirect(string location) =>
        new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } };

    private static ServiceProvider Services(FakeSite? site, params (string Key, string Value)[] settings) => Services(site, null, settings);

    private static ServiceProvider Services(FakeSite? site, ILoggerProvider? log, params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("Football:Leagues:0", "tur.1"), .. settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))])
            .Build();
        var services = new ServiceCollection()
            .AddLogging(logging =>
            {
                logging.SetMinimumLevel(LogLevel.Trace);
                if (log is not null)
                {
                    logging.AddProvider(log);
                }
            })
            .AddCore(configuration).AddInfrastructure(configuration, isProduction: true);
        if (site is not null)
        {
            // In place of the network, under everything the app put on top of it.
            services.PostConfigureAll<HttpClientFactoryOptions>(options =>
                options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = site));
        }

        return services.BuildServiceProvider();
    }

    private sealed class FakeSite(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        private readonly List<(string Url, bool HasAuthorization, bool HasKept)> _calls = [];

        public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; } = answer;

        public IReadOnlyList<(string Url, bool HasAuthorization, bool HasKept)> Calls
        {
            get
            {
                lock (_calls)
                {
                    return [.. _calls];
                }
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_calls)
            {
                _calls.Add((request.RequestUri!.AbsoluteUri, request.Headers.Contains("Authorization"), request.Headers.Contains("X-Kept")));
            }

            var response = Answer(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    /// <summary>Each line with everything that was going on around it, as a log that includes scopes shows it.</summary>
    private sealed class EverythingLogger : ILoggerProvider, ISupportExternalScope, ILogger
    {
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public List<string> Lines { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => _scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var line = $"{formatter(state, exception)} {exception}";
            _scopes.ForEachScope((scope, _) => line += $" => {scope}", state);
            Lines.Add(line);
        }

        public void Dispose()
        {
        }
    }

    private sealed class CapturingBuilder(IServiceProvider services) : HttpMessageHandlerBuilder
    {
        public override string? Name { get; set; }

        public override HttpMessageHandler PrimaryHandler { get; set; } = new HttpClientHandler();

        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];

        public override IServiceProvider Services => services;

        public override HttpMessageHandler Build() => throw new NotSupportedException();
    }
}
