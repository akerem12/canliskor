using CanliSkor.Api.Workers;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Options;
using CanliSkor.Core.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Api.Tests;

/// <summary>Player ratings are an extra that is off: what the server does without them, with them, and when they fail.</summary>
public class MatchRatingsWorkerTests
{
    /// <summary>Nobody's. Given even where none is expected to be used, in case this computer has a real one in its settings.</summary>
    private const string MadeUpKey = "madeupkeyfortests0000000000000000";

    [Theory]
    [InlineData(null, MadeUpKey, false, false)]
    [InlineData("true", "", false, true)]
    [InlineData("true", MadeUpKey, true, false)]
    public async Task Only_with_the_switch_and_a_key_is_anything_asked(string? enabled, string key, bool runs, bool warns)
    {
        var log = new Lines();
        await using var server = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("API_FOOTBALL_KEY", key);
            if (enabled is not null)
            {
                builder.UseSetting("ApiFootball:Enabled", enabled);
            }

            builder.ConfigureLogging(logging => logging.AddProvider(log));
            builder.ConfigureTestServices(services =>
            {
                services.AddTransient<IFootballDataProvider>(_ => new StubFootballDataProvider());
                services.PostConfigureAll<HttpClientFactoryOptions>(options =>
                    options.HttpMessageHandlerBuilderActions.Add(http => http.PrimaryHandler = new NoNetwork()));
            });
        });
        using var client = server.CreateClient();

        Assert.Equal("Healthy", await client.GetStringAsync("/health"));
        Assert.Equal(runs, server.Services.GetService<IMatchRatings>() is not null);
        Assert.Equal(runs, server.Services.GetServices<IHostedService>().Any(service => service is MatchRatingsWorker));
        Assert.Equal(warns, log.Said("API_FOOTBALL_KEY"));
        Assert.False(log.Said(MadeUpKey));
    }

    [Fact]
    public async Task It_keeps_its_rhythm_whatever_happens_in_a_round()
    {
        var time = new FakeTimeProvider();
        var start = time.GetUtcNow();
        var ratings = new FailingRatings(time);
        var playerRatings = new PlayerRatings(Microsoft.Extensions.Options.Options.Create(new PlayerRatingOptions()), time, ratings);
        using var worker = new MatchRatingsWorker(ratings, new MatchCompletion(null!, null!, playerRatings), null!, null!, time, NullLogger<MatchRatingsWorker>.Instance);

        await worker.StartAsync(default);
        for (var i = 0; ratings.Rounds.Count < 4; i++)
        {
            Assert.True(i < 2_000, "The rounds stopped.");
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5);
        }

        await worker.StopAsync(default);
        var rounds = ratings.Rounds;
        Assert.True(rounds[0] - start >= MatchRatingsWorker.AfterStart);
        Assert.All(rounds.Zip(rounds.Skip(1)), pair => Assert.True(pair.Second - pair.First >= MatchRatingsWorker.Rhythm));
    }

    private sealed class FailingRatings(TimeProvider timeProvider) : IMatchRatings
    {
        private readonly List<DateTimeOffset> _rounds = [];

        public IReadOnlyList<DateTimeOffset> Rounds
        {
            get
            {
                lock (_rounds)
                {
                    return [.. _rounds];
                }
            }
        }

        public Task<IReadOnlyList<(string LeagueCode, string MatchId)>> RefreshAsync(CancellationToken cancellationToken = default)
        {
            lock (_rounds)
            {
                _rounds.Add(timeProvider.GetUtcNow());
            }

            throw new InvalidOperationException("a mistake of ours");
        }

        public MatchRatings? Get(string leagueCode, string matchId) => null;
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("There is no network in a test.");
    }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        private readonly List<string> _lines = [];

        public bool Said(string text)
        {
            lock (_lines)
            {
                return _lines.Any(line => line.Contains(text, StringComparison.Ordinal));
            }
        }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lines)
            {
                _lines.Add($"{formatter(state, exception)} {exception}");
            }
        }

        public void Dispose()
        {
        }
    }
}
