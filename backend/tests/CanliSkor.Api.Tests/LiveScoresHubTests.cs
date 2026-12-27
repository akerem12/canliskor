using System.Text.Json;
using CanliSkor.Api.Hubs;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Polling;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace CanliSkor.Api.Tests;

/// <summary>
/// Real SignalR client against the in-memory server: subscribe, publish through the app's own
/// <see cref="IMatchUpdatePublisher"/>, and assert the JSON the client receives.
/// </summary>
public class LiveScoresHubTests(MatchEndpointsTests.Factory factory) : IClassFixture<MatchEndpointsTests.Factory>, IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly List<JsonElement> _received = [];
    private readonly SemaphoreSlim _receivedSignal = new(0);
    private HubConnection _connection = null!;

    public async Task InitializeAsync()
    {
        _connection = new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, LiveScoresHub.Path), o =>
            {
                // TestServer has no real sockets; long polling runs over its in-memory HTTP handler.
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();

        _connection.On<JsonElement>(nameof(ILiveScoresClient.MatchUpdated), message =>
        {
            lock (_received) _received.Add(message);
            _receivedSignal.Release();
        });
        _connection.On<JsonElement>(nameof(ILiveScoresClient.MatchDetailUpdated), message =>
        {
            lock (_received) _received.Add(message);
            _receivedSignal.Release();
        });

        _connection.On<JsonElement>(nameof(ILiveScoresClient.MatchListChanged), message =>
        {
            lock (_received) _received.Add(message);
            _receivedSignal.Release();
        });

        await _connection.StartAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Subscriber_receives_match_updates_for_its_league()
    {
        await _connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToLeague), "tur.1");

        await PublishAsync(Change("tur.1", "42", MatchChangeKind.Score));

        var message = await NextMessageAsync();
        Assert.True(message.GetProperty("scoreChanged").GetBoolean());
        Assert.False(message.GetProperty("statusChanged").GetBoolean());

        var match = message.GetProperty("match");
        Assert.Equal("42", match.GetProperty("id").GetString());
        Assert.Equal("Live", match.GetProperty("status").GetString()); // same string enums as REST
        Assert.Equal("2026-10-09T20:00:00+03:00", match.GetProperty("kickoff").GetString());
        Assert.Equal(1, match.GetProperty("score").GetProperty("home").GetInt32());
    }

    [Fact]
    public async Task All_leagues_of_the_page_take_one_call()
    {
        await _connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToLeagues), new[] { "tur.1", "eng.1" });

        await PublishAsync(Change("eng.1", "2", MatchChangeKind.Score));

        Assert.Equal("eng.1", (await NextMessageAsync()).GetProperty("match").GetProperty("leagueCode").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("tur.1", "xyz.9")]
    [InlineData("tur.1", null)]
    public async Task Leagues_nobody_follows_are_refused_in_one_call_too(params string?[]? leagues)
    {
        await Assert.ThrowsAsync<HubException>(() => _connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToLeagues), leagues));
        await Assert.ThrowsAsync<HubException>(() =>
            _connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToLeagues), Enumerable.Repeat("tur.1", 1_000).ToArray()));
    }

    [Fact]
    public async Task A_new_list_of_matches_is_announced_to_the_leagues_pages()
    {
        await _connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToLeagues), new[] { "tur.1" });

        await factory.Services.GetRequiredService<IMatchUpdatePublisher>().PublishListChangedAsync("tur.1", new DateOnly(2026, 10, 9));

        var message = await NextMessageAsync();
        Assert.Equal(("tur.1", "2026-10-09"), (message.GetProperty("leagueCode").GetString(), message.GetProperty("date").GetString()));
    }

    [Fact]
    public async Task Updates_for_other_leagues_are_not_received()
    {
        await _connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToLeague), "eng.1");

        // Messages on one connection arrive in order, so if the eng.1 message is the first one
        // we get, the tur.1 message sent before it was never delivered.
        await PublishAsync(Change("tur.1", "1", MatchChangeKind.Score));
        await PublishAsync(Change("eng.1", "2", MatchChangeKind.Score));

        var message = await NextMessageAsync();
        Assert.Equal("eng.1", message.GetProperty("match").GetProperty("leagueCode").GetString());
    }

    [Fact]
    public async Task A_connection_that_calls_without_end_is_slowed_down()
    {
        // What the site does on connecting, several times over, goes through.
        for (var i = 0; i < HubCallLimit.Burst; i++)
        {
            await _connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToLeague), "tur.1");
        }

        var ex = await Assert.ThrowsAsync<HubException>(async () =>
        {
            for (var i = 0; i < HubCallLimit.Burst; i++)
            {
                await _connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToLeague), "tur.1");
            }
        });

        Assert.Contains("Too many calls", ex.Message);
        // It is still connected and gets its updates.
        await PublishAsync(Change("tur.1", "42", MatchChangeKind.Score));
        Assert.Equal("tur.1", (await NextMessageAsync()).GetProperty("match").GetProperty("leagueCode").GetString());
    }

    [Fact]
    public async Task Subscribing_to_an_unknown_league_fails()
    {
        var ex = await Assert.ThrowsAsync<HubException>(() => _connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToLeague), "xyz.9"));

        Assert.Contains("Unknown league", ex.Message);
    }

    [Fact]
    public async Task Match_subscriber_receives_the_detail_of_its_match_only()
    {
        await _connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToMatch), "tur.1", "42");
        var viewers = factory.Services.GetRequiredService<MatchViewerRegistry>();
        Assert.Contains(("tur.1", "42"), viewers.Watched());

        // In order on one connection: if 42 is the first one we get, 41 was never delivered.
        await PublishDetailAsync("41");
        await PublishDetailAsync("42");

        var detail = await NextMessageAsync();
        Assert.Equal("42", detail.GetProperty("match").GetProperty("id").GetString());
        Assert.Equal("YellowCard", detail.GetProperty("events")[0].GetProperty("type").GetString()); // same shape as REST
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("lineups").ValueKind);

        await _connection.InvokeAsync(nameof(LiveScoresHub.UnsubscribeFromMatch), "tur.1", "42");
        Assert.DoesNotContain(("tur.1", "42"), viewers.Watched());
    }

    [Theory]
    [InlineData("xyz.9", "42")]  // league not followed
    [InlineData("tur.1", "abc")] // not an ESPN id
    [InlineData("tur.1", null)]  // null id from malformed client
    [InlineData(null, "42")]     // null league from malformed client
    public async Task Subscribing_to_an_unknown_match_fails(string? leagueCode, string? matchId)
    {
        var ex = await Assert.ThrowsAsync<HubException>(
            () => _connection.InvokeAsync(nameof(LiveScoresHub.SubscribeToMatch), leagueCode, matchId));

        Assert.Contains("Unknown match", ex.Message);
    }

    private Task PublishDetailAsync(string matchId) =>
        factory.Services.GetRequiredService<IMatchUpdatePublisher>().PublishDetailAsync(new MatchDetailSnapshot(
            new MatchDetail(
                Change("tur.1", matchId, MatchChangeKind.None).Match,
                [new MatchEvent(MatchEventType.YellowCard, "12'", TeamSide.Home, "Player", null)],
                []),
            DateTimeOffset.UtcNow));

    private Task PublishAsync(MatchChange change) =>
        factory.Services.GetRequiredService<IMatchUpdatePublisher>().PublishAsync([change]);

    private async Task<JsonElement> NextMessageAsync()
    {
        Assert.True(await _receivedSignal.WaitAsync(Timeout), "No MatchUpdated message received");
        lock (_received) return _received[0];
    }

    private static MatchChange Change(string leagueCode, string matchId, MatchChangeKind kinds) => new(
        new Match(matchId, leagueCode, new DateTimeOffset(2026, 10, 9, 17, 0, 0, TimeSpan.Zero), MatchStatus.Live, "20'",
            new Team("432", "Galatasaray", "Galatasaray", null),
            new Team("6870", "Kasimpasa", "Kasimpasa", null),
            new Score(1, 0)),
        kinds);
}
