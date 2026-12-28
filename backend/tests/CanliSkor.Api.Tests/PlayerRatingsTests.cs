using System.Text.Json;
using CanliSkor.Api.Hubs;
using CanliSkor.Api.Workers;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Api.Tests;

/// <summary>
/// Ratings on their way to a page: with the match when it is opened, over the live connection when only they change, and
/// the present ones after the connection was gone. The match is 77, 1-0 in its 20th minute, all the time.
/// </summary>
public sealed class PlayerRatingsTests : IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly GivenRatings _given = new();
    private readonly WebApplicationFactory<Program> _server;
    private readonly List<HubConnection> _connections = [];

    public PlayerRatingsTests() => _server = new MatchEndpointsTests.Factory().WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services => services.AddSingleton<IMatchRatings>(_given)));

    [Fact]
    public async Task Switched_off_the_answer_says_there_are_none()
    {
        await using var server = new MatchEndpointsTests.Factory().WithWebHostBuilder(builder => builder.UseSetting("PlayerRatings:Own", "false"));

        var detail = await OpenAsync(server);

        Assert.Equal(JsonValueKind.Null, detail.GetProperty("ratings").ValueKind);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("noRatings").ValueKind);
        Assert.Equal(JsonValueKind.Null, Striker(detail).GetProperty("statsSource").ValueKind);
    }

    [Fact]
    public async Task Opening_a_match_brings_the_ratings_and_asks_nobody()
    {
        _given.Rate(7.1m);

        var ratings = (await OpenAsync(_server)).GetProperty("ratings");

        Assert.Equal("ApiFootball", ratings.GetProperty("source").GetString());
        Assert.False(ratings.GetProperty("isFinal").GetBoolean());
        Assert.Equal(JsonValueKind.Null, ratings.GetProperty("version").ValueKind);
        Assert.Equal(JsonValueKind.Null, ratings.GetProperty("bestPlayerId").ValueKind);
        var striker = ratings.GetProperty("players").GetProperty("9");
        Assert.Equal(7.1m, striker.GetProperty("value").GetDecimal());
        Assert.Equal("[[18,6.8],[20,7.1]]", striker.GetProperty("history").GetRawText());
        Assert.Equal(JsonValueKind.Null, striker.GetProperty("parts").ValueKind);
        Assert.Equal(0, _given.Asked);
    }

    [Fact]
    public async Task Our_own_says_what_it_is_and_gives_no_number_without_enough_data()
    {
        await using var server = new MatchEndpointsTests.Factory();

        var detail = await OpenAsync(server);
        var ratings = detail.GetProperty("ratings");

        Assert.Equal("NoStatistics", detail.GetProperty("noRatings").GetString());
        Assert.Equal(("CanliSkor", CanliSkorRating.Version), (ratings.GetProperty("source").GetString(), ratings.GetProperty("version").GetString()));
        var striker = ratings.GetProperty("players").GetProperty("9");
        Assert.Equal(JsonValueKind.Null, striker.GetProperty("value").ValueKind);
        // The goal was a penalty, which the events tell.
        Assert.Equal("""[{"kind":"Goals","value":0.5}]""", striker.GetProperty("parts").GetRawText());
        Assert.False(ratings.GetProperty("players").TryGetProperty("20", out _));
    }

    /// <summary>The score stays 1-0 from beginning to end.</summary>
    [Fact]
    public async Task A_new_rating_reaches_the_open_page_and_a_page_that_was_away_finds_it_on_return()
    {
        _given.Rate(7.1m);
        var opened = await OpenAsync(_server);
        var page = await ConnectAsync();
        var elsewhere = await ConnectAsync(matchId: "78");

        _given.Rate(7.6m, news: true);
        await using var rounds = await RoundsAsync();
        var pushed = await page.NextAsync();
        Assert.Equal(7.6m, Rating(pushed));
        Assert.Equal(opened.GetProperty("match").GetProperty("score").GetRawText(), pushed.GetProperty("match").GetProperty("score").GetRawText());
        Assert.Equal(opened.GetProperty("lastUpdatedUtc").GetDateTimeOffset(), pushed.GetProperty("lastUpdatedUtc").GetDateTimeOffset());

        // Away: what is sent now is missed. Back again the page asks once, and is told the next change as before.
        await page.Connection.StopAsync();
        _given.Rate(6.4m, news: true);
        await rounds.UntilTakenAsync(_given);
        page = await ConnectAsync();
        Assert.Equal(6.4m, Rating(await OpenAsync(_server)));

        _given.Rate(6.9m, news: true);
        await rounds.UntilTakenAsync(_given);
        Assert.Equal(6.9m, Rating(await page.NextAsync()));

        // Somebody with another match open heard nothing of it.
        Assert.Equal(0, elsewhere.Waiting);
    }

    [Fact]
    public async Task The_last_look_after_the_whistle_is_pushed_although_nothing_else_is_any_more()
    {
        _given.Rate(7.1m);
        await OpenAsync(_server);
        var page = await ConnectAsync();
        var store = _server.Services.GetRequiredService<IMatchStore>();
        var live = (await store.GetDetailAsync("tur.1", "77"))!;
        await store.SetDetailAsync(live with { Detail = Finished(live.Detail) });

        _given.Rate(8.2m, news: true, isFinal: true);
        await using var rounds = await RoundsAsync();

        var ratings = (await page.NextAsync()).GetProperty("ratings");
        Assert.True(ratings.GetProperty("isFinal").GetBoolean());
        Assert.Equal("9", ratings.GetProperty("bestPlayerId").GetString());
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var connection in _connections)
        {
            await connection.DisposeAsync();
        }

        await _server.DisposeAsync();
    }

    private static MatchDetail Finished(MatchDetail live)
    {
        TeamLineup Played(TeamLineup lineup, string prefix) => lineup with
        {
            Rows = [.. lineup.Rows.Select(row => (IReadOnlyList<LineupPlayer>)[.. row.Select(p => p with { Id = prefix + p.Id, MinutesPlayed = 90 })])],
        };

        return live with
        {
            Match = live.Match with { Status = MatchStatus.Finished, Clock = "FT" },
            Lineups = new MatchLineups(Played(live.Lineups!.Home, ""), Played(live.Lineups.Away, "9")),
        };
    }

    private static async Task<JsonElement> OpenAsync(WebApplicationFactory<Program> server)
    {
        using var client = server.CreateClient();
        return JsonDocument.Parse(await client.GetStringAsync("/api/leagues/tur.1/matches/77")).RootElement;
    }

    private static decimal Rating(JsonElement detail) => detail.GetProperty("ratings").GetProperty("players").GetProperty("9").GetProperty("value").GetDecimal();

    private static JsonElement Striker(JsonElement detail) => detail.GetProperty("lineups").GetProperty("home").GetProperty("rows")[1][0];

    private async Task<Page> ConnectAsync(string matchId = "77")
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(_server.Server.BaseAddress, LiveScoresHub.Path), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _server.Server.CreateHandler();
            })
            .Build();
        _connections.Add(connection);
        var page = new Page(connection);
        await connection.StartAsync();
        await connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToMatch), "tur.1", matchId);
        return page;
    }

    private async Task<Rounds> RoundsAsync()
    {
        var rounds = new Rounds(ActivatorUtilities.CreateInstance<MatchRatingsWorker>(_server.Services), (FakeTimeProvider)_server.Services.GetRequiredService<TimeProvider>());
        await rounds.UntilTakenAsync(_given);
        return rounds;
    }

    /// <summary>The app's own worker, with the clock turned for it.</summary>
    private sealed class Rounds(MatchRatingsWorker worker, FakeTimeProvider time) : IAsyncDisposable
    {
        private bool _started;

        public async Task UntilTakenAsync(GivenRatings given)
        {
            if (!_started)
            {
                await worker.StartAsync(default);
                _started = true;
            }

            for (var i = 0; given.HasNews; i++)
            {
                Assert.True(i < 2_000, "The rounds stopped.");
                time.Advance(TimeSpan.FromSeconds(1));
                await Task.Delay(5);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await worker.StopAsync(default);
            worker.Dispose();
        }
    }

    private sealed class Page
    {
        private readonly Queue<JsonElement> _received = new();
        private readonly SemaphoreSlim _signal = new(0);

        public Page(HubConnection connection)
        {
            Connection = connection;
            connection.On<JsonElement>(nameof(ILiveScoresClient.MatchDetailUpdated), detail =>
            {
                lock (_received)
                {
                    _received.Enqueue(detail);
                }

                _signal.Release();
            });
        }

        public HubConnection Connection { get; }

        public int Waiting => _signal.CurrentCount;

        public async Task<JsonElement> NextAsync()
        {
            Assert.True(await _signal.WaitAsync(Patience), "No detail was pushed.");
            lock (_received)
            {
                return _received.Dequeue();
            }
        }
    }

    /// <summary>In place of the source: everybody has the rating a test gives them.</summary>
    private sealed class GivenRatings : IMatchRatings
    {
        private readonly Lock _lock = new();
        private MatchRatings? _ratings;
        private bool _hasNews;

        public int Asked { get; private set; }

        public bool HasNews
        {
            get
            {
                lock (_lock)
                {
                    return _hasNews;
                }
            }
        }

        public void Rate(decimal striker, bool news = false, bool isFinal = false)
        {
            PlayerRating Of(decimal value) => new(value, [new RatingPoint(18, 6.8m), new RatingPoint(20, value)]);
            lock (_lock)
            {
                _ratings = new MatchRatings("tur.1", "77", RatingSource.ApiFootball, new DateTimeOffset(2026, 10, 9, 17, 20, 0, TimeSpan.Zero), isFinal, new Dictionary<string, PlayerRating>
                {
                    ["1"] = Of(6.5m), ["9"] = Of(striker), ["91"] = Of(6.5m), ["99"] = Of(6.6m),
                });
                _hasNews = news;
            }
        }

        public Task<IReadOnlyList<(string LeagueCode, string MatchId)>> RefreshAsync(CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                Asked++;
                IReadOnlyList<(string, string)> news = _hasNews ? [("tur.1", "77")] : [];
                _hasNews = false;
                return Task.FromResult(news);
            }
        }

        public MatchRatings? Get(string leagueCode, string matchId)
        {
            lock (_lock)
            {
                return (leagueCode, matchId) == ("tur.1", "77") ? _ratings : null;
            }
        }
    }
}
