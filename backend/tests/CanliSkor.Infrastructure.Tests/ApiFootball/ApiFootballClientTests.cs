using System.Net;
using System.Net.Http.Headers;
using CanliSkor.Core.Abstractions;
using CanliSkor.Infrastructure.ApiFootball;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CanliSkor.Infrastructure.Tests.ApiFootball;

/// <summary>What is sent, what mustn't get out, and what every kind of refusal leads to.</summary>
public class ApiFootballClientTests
{
    [Theory]
    [InlineData(null, RatingsApp.Key)]
    [InlineData("false", RatingsApp.Key)]
    [InlineData("true", null)]
    [InlineData("true", "")]
    [InlineData("true", "   ")]
    [InlineData("true", "too-short")]
    [InlineData("true", "with a space and\r\nanother: header 0123456789")]
    public async Task Without_the_switch_or_a_key_nothing_of_it_exists(string? enabled, string? key)
    {
        await using var app = new RatingsApp();
        await using var services = app.Services(
            ("ApiFootball:Enabled", enabled), ("ApiFootball:Leagues:0", "tur.1"), (ApiFootballOptions.KeySettingName, key));

        Assert.Null(services.GetService<IMatchRatings>());
        Assert.Null(services.GetService<ApiFootballClient>());
        var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(ApiFootballClient.HttpClientName);
        Assert.Empty(client.DefaultRequestHeaders);
        Assert.NotNull(services.GetService<IFootballDataProvider>());
    }

    [Theory]
    [InlineData("ApiFootball:Leagues:0", "esp.1")]
    [InlineData("ApiFootball:Interval", "00:00:05")]
    [InlineData("ApiFootball:KeepUnused", "-1")]
    public async Task Settings_that_cannot_be_are_refused(string name, string value)
    {
        await using var app = new RatingsApp(settings: (name, value));

        Assert.Throws<OptionsValidationException>(() => app.Quota.IsKnown && app.Ratings.Get("tur.1", "1") is null);
    }

    [Fact]
    public async Task The_key_goes_in_a_header_to_the_one_address_and_nowhere_else()
    {
        await using var app = new RatingsApp();
        app.Offer();
        await app.OpenAsync();
        await app.PassAsync(TimeSpan.FromMinutes(20));

        Assert.NotEmpty(app.Site.Players);
        Assert.All(app.Site.Requests, request =>
        {
            Assert.Equal(("https", "v3.football.api-sports.io", HttpMethod.Get, RatingsApp.Key), (request.Scheme, request.Host, request.Method, request.Key));
            Assert.DoesNotContain(RatingsApp.Key, request.PathAndQuery);
        });
        Assert.NotEmpty(app.Log);
        Assert.DoesNotContain(app.Log, line => line.Contains(RatingsApp.Key, StringComparison.Ordinal) || line.Contains("personal", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        await using var app = new RatingsApp();
        app.Site.Instead = (_, _) => Task.FromResult<HttpResponseMessage?>(
            new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://v3.football.api-sports.io/elsewhere") } });

        Assert.False(await app.Client.AskForCountAsync(default));

        Assert.Equal("/status", Assert.Single(app.Site.Requests).PathAndQuery);
        await Assert.ThrowsAsync<HttpRequestException>(() => app.Http.CreateClient(ApiFootballClient.HttpClientName).GetAsync("https://attacker.test/"));
        Assert.Single(app.Site.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, null)]
    [InlineData(HttpStatusCode.Forbidden, null)]
    [InlineData(HttpStatusCode.OK, "token")]
    [InlineData(HttpStatusCode.OK, "access")]
    [InlineData(HttpStatusCode.OK, "plan")]
    public async Task Refused_it_waits_an_hour_and_then_asks_what_costs_nothing(HttpStatusCode status, string? error)
    {
        await using var app = await KnowingTheCount();
        app.Site.Instead = (_, _) => Task.FromResult<HttpResponseMessage?>(
            error is null ? new HttpResponseMessage(status) { Content = new StringContent("personal@example.org") } : FakeApiFootball.Json(FakeApiFootball.Error(error)));

        var answer = await app.Client.GetPlayersAsync(1, keep: 0, default);
        Assert.Equal((true, null), (answer.WasSent, answer.Value));
        app.Site.Instead = null;

        app.Time.Advance(TimeSpan.FromMinutes(59));
        Assert.False(await app.Client.AskForCountAsync(default));
        Assert.False((await app.Client.GetPlayersAsync(1, keep: 0, default)).WasSent);
        Assert.Equal(2, app.Site.Requests.Count);

        app.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.False((await app.Client.GetPlayersAsync(1, keep: 0, default)).WasSent);
        Assert.True(await app.Client.AskForCountAsync(default));
        Assert.True((await app.Client.GetPlayersAsync(1, keep: 0, default)).WasSent);
        Assert.DoesNotContain(app.Log, line => line.Contains("personal", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(600, null, 600)]
    [InlineData(null, 600, 600)]
    [InlineData(5, null, 60)]
    [InlineData(null, null, 60)]
    [InlineData(-5, null, 60)]
    [InlineData(null, -600, 60)]
    public async Task Too_many_requests_means_a_break_as_long_as_the_site_wants_and_a_minute_at_least(int? seconds, int? dateIn, int expected)
    {
        await using var app = await KnowingTheCount();
        app.Site.Instead = (_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            if (seconds is >= 0)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds.Value));
            }
            else if (seconds is not null)
            {
                response.Headers.TryAddWithoutValidation("Retry-After", "-5");
            }
            else if (dateIn is not null)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(app.Time.GetUtcNow().AddSeconds(dateIn.Value));
            }

            return Task.FromResult<HttpResponseMessage?>(response);
        };

        await app.Client.GetPlayersAsync(1, keep: 0, default);
        app.Site.Instead = null;

        app.Time.Advance(TimeSpan.FromSeconds(expected - 1));
        Assert.False((await app.Client.GetPlayersAsync(1, keep: 0, default)).WasSent);
        app.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.True((await app.Client.GetPlayersAsync(1, keep: 0, default)).WasSent);
    }

    [Fact]
    public async Task Errors_with_status_200_are_told_apart()
    {
        await using var app = await KnowingTheCount();

        // About this one request: the next may be sent.
        await Fail(app, "fixture");
        Assert.True((await app.Client.GetPlayersAsync(1, keep: 0, default)).WasSent);

        // Too fast: a minute.
        await Fail(app, "rateLimit");
        Assert.False((await app.Client.GetPlayersAsync(1, keep: 0, default)).WasSent);
        app.Time.Advance(TimeSpan.FromMinutes(1));

        // Used up: until the count begins anew, which is asked for.
        await Fail(app, "requests");
        app.Time.Advance(TimeSpan.FromHours(3));
        Assert.False((await app.Client.GetPlayersAsync(1, keep: 0, default)).WasSent);
        Assert.True(app.Quota.IsKnown);
        app.Time.SetUtcNow(new DateTimeOffset(2026, 12, 28, 0, 6, 0, TimeSpan.Zero));
        Assert.False(app.Quota.IsKnown);
        Assert.True(await app.Client.AskForCountAsync(default));
        Assert.True((await app.Client.GetPlayersAsync(1, keep: 0, default)).WasSent);

        static async Task Fail(RatingsApp app, string error)
        {
            app.Site.Instead = (_, _) => Task.FromResult<HttpResponseMessage?>(FakeApiFootball.Json(FakeApiFootball.Error(error)));
            var answer = await app.Client.GetPlayersAsync(1, keep: 0, default);
            Assert.Equal((true, null), (answer.WasSent, answer.Value));
            app.Site.Instead = null;
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>personal@example.org</html>")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"errors":["personal@example.org"],"response":[]}""")]
    [InlineData("""{"errors":"personal@example.org","response":[]}""")]
    [InlineData("""{"errors":[],"response":null}""")]
    [InlineData("""{"errors":[],"response":{"personal":"personal@example.org"}}""")]
    public async Task An_answer_that_makes_no_sense_is_no_answer_and_is_not_logged(string body)
    {
        await using var app = await KnowingTheCount();
        app.Site.Instead = (_, _) => Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });

        Assert.Null((await app.Client.GetPlayersAsync(1, keep: 0, default)).Value);
        Assert.Null((await app.Client.GetFixturesAsync(new DateOnly(2026, 12, 27), keep: 0, default)).Value);
        Assert.DoesNotContain(app.Log, line => line.Contains("personal", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Seen in both forms: zeros in the Premier League of 2026, nothing at all in the Süper Lig of 2024.</summary>
    [Fact]
    public async Task A_count_left_out_for_some_is_a_zero_and_one_left_out_for_all_is_unknown()
    {
        await using var app = await KnowingTheCount();
        app.Site.Instead = (_, _) => Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {"errors":[],"response":[{"team":{"id":1},"players":[
                  {"player":{"id":1,"name":"Two tackles"},"statistics":[{"games":{"minutes":90,"rating":"6.9"},"tackles":{"total":2,"blocks":null},"passes":{"total":30,"accuracy":"20"}}]},
                  {"player":{"id":2,"name":"None"},"statistics":[{"games":{"minutes":90,"rating":"6.7"},"tackles":{"total":null,"blocks":null},"passes":{"total":null}}]},
                  {"player":{"id":3,"name":"On the bench"},"statistics":[{"games":{"minutes":null,"rating":null},"tackles":{"total":null}}]}]}]}
                """),
        });

        var players = (await app.Client.GetPlayersAsync(1, keep: 0, default)).Value!.Single().Players;

        Assert.Equal([2, 0, null], players.Select(player => player.Stats.TotalTackles));
        Assert.All(players, player => Assert.Null(player.Stats.BlockedShots));
        // Nobody plays without a pass: none told means not known.
        Assert.Null(players[1].Stats.TotalPasses);
        Assert.Equal([90, 90, null], players.Select(player => player.Minutes));
    }

    [Fact]
    public async Task A_player_with_odd_fields_does_not_cost_the_others_theirs()
    {
        await using var app = await KnowingTheCount();
        app.Site.Instead = (_, _) => Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {"errors":[],"response":[{"team":{"id":1},"players":[
                  {"player":{"id":1,"name":"Text"},"statistics":[{"games":{"number":"7","rating":"6.9"}}]},
                  {"player":{"id":2,"name":"Number"},"statistics":[{"games":{"number":8,"rating":7.4}}]},
                  {"player":{"id":3,"name":"Zero"},"statistics":[{"games":{"number":9,"rating":"0"}}]},
                  {"player":{"id":4,"name":"Too much"},"statistics":[{"games":{"number":10,"rating":"72"}}]},
                  {"player":{"id":5,"name":"Negative"},"statistics":[{"games":{"number":11,"rating":"-6.1"}}]},
                  {"player":{"id":6,"name":"No number"},"statistics":[{"games":{"number":null,"rating":"NaN"}}]},
                  {"player":{"id":7,"name":"Comma"},"statistics":[{"games":{"number":12,"rating":"7,2"}}]},
                  {"player":{"id":8,"name":"Nothing"},"statistics":[]},
                  {"player":{"id":9,"name":"Null"},"statistics":[{"games":null}]},
                  {"player":{"id":null,"name":"Nobody"},"statistics":[{"games":{"number":13,"rating":"7.0"}}]},
                  {"player":null}, null, 5]},
                  {"team":null,"players":[]}]}
                """),
        });

        var team = Assert.Single((await app.Client.GetPlayersAsync(1, keep: 0, default)).Value!);

        Assert.Equal(9, team.Players.Count);
        Assert.Equal([(1, 7, 6.9m), (2, 8, 7.4m)], team.Players.Where(p => p.Rating is not null).Select(p => (p.Id, p.Number!.Value, p.Rating!.Value)));
    }

    [Fact]
    public async Task A_site_that_does_not_answer_is_left_alone_for_a_while()
    {
        await using var app = await KnowingTheCount();
        app.Site.Instead = (_, _) => throw new HttpRequestException("down");
        for (var i = 0; i < 6; i++)
        {
            Assert.Null((await app.Client.GetPlayersAsync(1, keep: 0, default)).Value);
        }

        // The count and three attempts.
        Assert.Equal(4, app.Site.Requests.Count);
    }

    [Fact]
    public async Task Whoever_stops_the_server_is_not_kept_waiting()
    {
        await using var app = await KnowingTheCount();
        app.Site.Instead = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        };
        using var stopping = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.Client.GetPlayersAsync(1, keep: 0, stopping.Token));

        // And the next one gets its turn.
        app.Site.Instead = null;
        Assert.True((await app.Client.GetPlayersAsync(1, keep: 0, default)).WasSent);
    }

    [Fact]
    public async Task One_request_at_a_time()
    {
        await using var app = await KnowingTheCount();
        var (now, most) = (0, 0);
        app.Site.Instead = async (_, ct) =>
        {
            most = Math.Max(most, Interlocked.Increment(ref now));
            await Task.Delay(20, ct);
            Interlocked.Decrement(ref now);
            return null;
        };

        await Task.WhenAll(Enumerable.Range(1, 5).Select(id => app.Client.GetPlayersAsync(id, keep: 0, default)));

        Assert.Equal((5, 1), (app.Site.Players.Count(), most));
    }

    private static async Task<RatingsApp> KnowingTheCount()
    {
        var app = new RatingsApp();
        Assert.True(await app.Client.AskForCountAsync(default));
        return app;
    }

    /// <summary>Numbers as numbers and as text, some of them missing: a gap stays a gap and isn't a zero.</summary>
    [Fact]
    public async Task Detailed_statistics_come_along_with_a_rating()
    {
        await using var app = await KnowingTheCount();
        app.Site.Teams[1] =
        [
            FakeApiFootball.Team(998, new
            {
                player = new { id = 5, name = "I. Caglayan" },
                statistics = new[]
                {
                    new
                    {
                        games = new { minutes = 80, number = 1, position = "M", rating = "7.2", captain = false, substitute = false },
                        shots = new { total = 3, on = (int?)null },
                        passes = new { total = (object)41, key = (int?)2, accuracy = "35" },
                        tackles = new { total = (int?)3, blocks = (int?)null, interceptions = (int?)0 },
                        duels = new { total = (int?)12, won = (int?)7 },
                        dribbles = new { attempts = (int?)2, success = (int?)3, past = (int?)null },
                        penalty = new { won = (int?)null, commited = (int?)1, scored = 0, missed = 0, saved = (int?)null },
                    },
                },
            }),
        ];

        var stats = Assert.Single(Assert.Single((await app.Client.GetPlayersAsync(1, keep: 0, default)).Value!).Players).Stats;

        Assert.Equal((41, 35, 2), (stats.TotalPasses, stats.AccuratePasses, stats.KeyPasses));
        Assert.Equal((3, null, 0, null), (stats.TotalTackles, stats.TacklesWon, stats.Interceptions, stats.BlockedShots));
        Assert.Equal((7, 5), (stats.DuelsWon, stats.DuelsLost));
        Assert.Equal((1, 0, null), (stats.PenaltiesConceded, stats.PenaltiesMissed, stats.PenaltiesSaved));
        // More dribbles won than tried can't be.
        Assert.Equal((2, null), (stats.TotalDribbles, stats.SuccessfulDribbles));
    }
}
