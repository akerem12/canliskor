using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Notifications;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CanliSkor.Api.Tests;

public class PushEndpointsTests : IClassFixture<PushEndpointsTests.PushFactory>
{
    private const string Subscriptions = "/api/push/subscriptions";
    private const string SecretHeader = "X-Push-Secret";

    // Valid Web Push keys: 65-byte uncompressed P-256 point (starts with 0x04) and 16-byte auth secret in base64url.
    private static readonly string ValidP256dh = Base64UrlOf([0x04, .. Enumerable.Range(1, 64).Select(i => (byte)i)]);
    private static readonly string ValidAuth = Base64UrlOf([.. Enumerable.Range(1, 16).Select(i => (byte)i)]);
    private static readonly string OtherAuth = Base64UrlOf([.. Enumerable.Range(101, 16).Select(i => (byte)i)]);

    private readonly PushFactory _factory;
    private readonly HttpClient _client;
    private readonly PushSubscriberRegistry _registry;
    private readonly string _endpoint = $"https://web.push.apple.com/{Guid.NewGuid():N}";
    private readonly string _token = $"dYv3example-token_{Guid.NewGuid():N}:APA91bExample";

    public PushEndpointsTests(PushFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add(TestPeer.Header, TestPeer.Someone());
        _registry = factory.Services.GetRequiredService<PushSubscriberRegistry>();
    }

    [Fact]
    public async Task Key_is_a_public_key_browsers_can_subscribe_with()
    {
        using var json = JsonDocument.Parse(await _client.GetStringAsync("/api/push/key"));

        // 65 bytes in base64url.
        Assert.Equal(87, json.RootElement.GetProperty("publicKey").GetString()!.Length);
    }

    [Fact]
    public async Task Registering_hands_out_what_the_browser_updates_its_subscription_with()
    {
        var made = await RegisterAsync(Browser(teamIds: ["432"]));

        using var response = await SendAsync(HttpMethod.Put, made, Browser(teamIds: ["432", "436"], language: "tr"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var subscriber = Mine();
        Assert.Equal(made.Id, subscriber.Id);
        Assert.Equal(["432", "436"], subscriber.TeamIds.Order());
        Assert.Equal("tr", subscriber.Language);
        Assert.True(subscriber.KickoffReminder);
        Assert.False(subscriber.LineupAlerts);
    }

    [Fact]
    public async Task Without_a_database_the_answer_does_not_claim_that_anything_was_stored()
    {
        using var response = await _client.PostAsJsonAsync(Subscriptions, Browser());

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("active", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("memory", json.RootElement.GetProperty("storage").GetString());
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task Unsubscribing_forgets_the_browser()
    {
        var made = await RegisterAsync(Browser());

        using var response = await SendAsync(HttpMethod.Delete, made);
        using var again = await SendAsync(HttpMethod.Delete, made);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.DoesNotContain(_registry.All(), s => s.Endpoint == _endpoint);
    }

    [Fact]
    public async Task Nobody_changes_or_ends_a_subscription_that_is_not_theirs()
    {
        var device = Guid.NewGuid().ToString();
        var victim = await RegisterAsync(Browser(teamIds: ["432"], deviceId: device));
        var stranger = await RegisterAsync(Browser(endpoint: $"{_endpoint}-stranger", auth: OtherAuth));

        // Everything but the secret: the id, the address, the keys and the device id.
        foreach (var secret in new[] { null, "", "wrong", stranger.Secret })
        {
            using var change = await SendAsync(HttpMethod.Put, victim with { Secret = secret! }, Browser(teamIds: ["999"], deviceId: device));
            using var removal = await SendAsync(HttpMethod.Delete, victim with { Secret = secret! });

            // The same as for an id that doesn't exist.
            Assert.Equal(HttpStatusCode.NotFound, change.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, removal.StatusCode);
        }

        Assert.Equal(["432"], Mine().TeamIds);
    }

    [Fact]
    public async Task A_known_address_is_not_handed_over_without_its_keys()
    {
        await RegisterAsync(Browser(teamIds: ["432"]));

        using var response = await _client.PostAsJsonAsync(Subscriptions, Browser(teamIds: ["999"], auth: OtherAuth));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(["432"], Mine().TeamIds);
    }

    [Fact]
    public async Task The_same_device_id_replaces_nobodys_subscription()
    {
        var device = Guid.NewGuid().ToString();
        await RegisterAsync(Browser(deviceId: device));

        await RegisterAsync(Browser(endpoint: $"{_endpoint}-second", auth: OtherAuth, deviceId: device));

        Assert.Equal(2, _registry.All().Count(s => s.DeviceId == device));
    }

    [Fact]
    public async Task A_browser_that_got_a_new_address_is_kept_once()
    {
        var made = await RegisterAsync(Browser());

        using var response = await SendAsync(HttpMethod.Put, made, Browser(endpoint: $"{_endpoint}-second", auth: OtherAuth));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal($"{_endpoint}-second", Assert.Single(_registry.All(), s => s.Id == made.Id).Endpoint);
        Assert.DoesNotContain(_registry.All(), s => s.Endpoint == _endpoint);
    }

    [Theory]
    [InlineData("PUT", "/api/push/subscription")]
    [InlineData("DELETE", "/api/push/subscription?endpoint=https%3A%2F%2Fweb.push.apple.com%2Fx")]
    public async Task The_old_calls_that_took_the_address_for_proof_are_gone(string method, string url)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("https://example.org/push")]
    [InlineData("http://localhost:5272/health")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://fcm.googleapis.com@example.org/x")]
    [InlineData("")]
    public async Task An_endpoint_that_is_no_push_service_is_refused(string endpoint)
    {
        using var response = await _client.PostAsJsonAsync(Subscriptions, Browser(endpoint: endpoint));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_android_app_is_registered_only_once_its_phone_has_answered()
    {
        using var asked = await _client.PostAsJsonAsync(Subscriptions, Phone());
        var body = await asked.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        Assert.Contains("verify", body);
        Assert.DoesNotContain(_registry.All(), s => s.Endpoint == _token);

        // The secret goes to the phone and isn't in the answer, where whoever knows the token would get it.
        var (token, claim) = Assert.Single(_factory.Verifier.Sent, sent => sent.Token == _token);
        Assert.DoesNotContain(claim.Secret, body);

        using var confirmed = await SendAsync(HttpMethod.Put, new Made(claim.Id, claim.Secret), Phone());

        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var subscriber = Assert.Single(_registry.All(), s => s.Endpoint == token);
        Assert.Equal(PushChannel.Fcm, subscriber.Channel);
        Assert.Equal(["432"], subscriber.TeamIds);
    }

    [Theory]
    [InlineData(PushOutcome.Gone, HttpStatusCode.BadRequest)]
    [InlineData(PushOutcome.Failed, HttpStatusCode.ServiceUnavailable)]
    public async Task When_the_phone_cannot_be_reached_nobody_is_told_that_all_is_well(PushOutcome outcome, HttpStatusCode expected)
    {
        _factory.Verifier.Outcome = outcome;
        try
        {
            using var response = await _client.PostAsJsonAsync(Subscriptions, Phone());
            Assert.Equal(expected, response.StatusCode);
        }
        finally
        {
            _factory.Verifier.Outcome = PushOutcome.Sent;
        }

        // The next try needn't wait.
        using var next = await _client.PostAsJsonAsync(Subscriptions, Phone());
        Assert.Equal(HttpStatusCode.Accepted, next.StatusCode);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("https://example.org/a-url-is-not-a-token-however-long-it-is")]
    public async Task A_token_that_is_no_firebase_token_is_refused(string token)
    {
        using var response = await _client.PostAsJsonAsync(Subscriptions, new { token, kickoffReminder = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_subscription_without_keys_is_refused()
    {
        using var response = await _client.PostAsJsonAsync(Subscriptions, new { endpoint = _endpoint, kickoffReminder = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Muted_matches_are_kept_with_the_subscriber()
    {
        await RegisterAsync(new
        {
            endpoint = _endpoint,
            keys = new { p256dh = ValidP256dh, auth = ValidAuth },
            teamIds = new[] { "436" },
            mutedMatchIds = new[] { "401888259" },
            kickoffReminder = true,
            lineupAlerts = true,
        });

        Assert.Equal(["401888259"], Mine().Muted);
    }

    [Fact]
    public async Task Followed_players_are_kept_with_the_subscriber_and_changed_with_it()
    {
        var made = await RegisterAsync(With(new { id = "45843", alerts = new[] { "goal", "best", "unheard-of" } }, new { id = "9", alerts = Array.Empty<string>() }));
        Assert.Equal(("45843", PlayerAlerts.Goal | PlayerAlerts.Best), (Assert.Single(Mine().Players).Key, Assert.Single(Mine().Players).Value));

        using var changed = await SendAsync(HttpMethod.Put, made, With(new { id = "45843", alerts = new[] { "card" } }));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(PlayerAlerts.Card, Mine().Players["45843"]);

        // A page from before there were players doesn't send any.
        using var older = await SendAsync(HttpMethod.Put, made, Browser(teamIds: ["432"]));
        Assert.Equal(HttpStatusCode.OK, older.StatusCode);
        Assert.Empty(Mine().Players);
    }

    [Fact]
    public async Task Quiet_hours_and_hidden_scores_are_kept_and_changed_with_the_subscriber()
    {
        object With(object? quietHours, bool hideScores) => new
        {
            endpoint = _endpoint,
            keys = new { p256dh = ValidP256dh, auth = ValidAuth },
            teamIds = new[] { "432" },
            quietHours,
            hideScores,
        };
        var made = await RegisterAsync(With(new { from = 23, to = 7 }, true));
        Assert.Equal((new QuietHours(23, 7), true), (Mine().Quiet, Mine().HideScores));

        using var changed = await SendAsync(HttpMethod.Put, made, With(null, false));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal((null, false), (Mine().Quiet, Mine().HideScores));

        foreach (var wrong in new object[] { new { from = 7, to = 7 }, new { from = 7 }, new { from = 24, to = 7 }, new { from = -1, to = 7 } })
        {
            using var refused = await SendAsync(HttpMethod.Put, made, With(wrong, false));
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
    }

    [Fact]
    public async Task Too_many_players_or_one_without_a_numeric_id_are_refused()
    {
        object Player(string? id) => new { id, alerts = new[] { "goal" } };

        foreach (var players in new[] { Enumerable.Range(1, PushSubscriber.MaxPlayers + 1).Select(id => Player($"{id}")).ToArray(), [Player("9' or 1=1")], [Player(null)] })
        {
            using var response = await _client.PostAsJsonAsync(Subscriptions, With(players));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        await RegisterAsync(With([.. Enumerable.Range(1, PushSubscriber.MaxPlayers).Select(id => Player($"{id}"))]));
        Assert.Equal(PushSubscriber.MaxPlayers, Mine().Players.Count);
    }

    [Fact]
    public async Task A_device_id_that_is_no_id_is_left_out()
    {
        await RegisterAsync(Browser(deviceId: "<script>"));

        Assert.Null(Mine().DeviceId);
    }

    [Fact]
    public async Task A_subscription_with_malformed_keys_or_non_numeric_ids_is_refused()
    {
        using var badKeys = await _client.PostAsJsonAsync(Subscriptions, new
        {
            endpoint = _endpoint,
            keys = new { p256dh = "short", auth = "short" },
            kickoffReminder = true,
        });
        Assert.Equal(HttpStatusCode.BadRequest, badKeys.StatusCode);

        using var badIds = await _client.PostAsJsonAsync(Subscriptions, Browser(teamIds: ["not-a-number"]));
        Assert.Equal(HttpStatusCode.BadRequest, badIds.StatusCode);
    }

    private async Task<Made> RegisterAsync(object registration)
    {
        using var response = await _client.PostAsJsonAsync(Subscriptions, registration);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Made>())!;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Made made, object? body = null)
    {
        using var request = new HttpRequestMessage(method, $"{Subscriptions}/{made.Id}");
        if (made.Secret is not null)
        {
            request.Headers.Add(SecretHeader, made.Secret);
        }

        request.Content = body is null ? null : JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    private PushSubscriber Mine() => Assert.Single(_registry.All(), s => s.Endpoint == _endpoint);

    private object Browser(string? endpoint = null, string[]? teamIds = null, string language = "en", string? deviceId = null, string? auth = null) => new
    {
        endpoint = endpoint ?? _endpoint,
        deviceId,
        keys = new { p256dh = ValidP256dh, auth = auth ?? ValidAuth },
        language,
        teamIds = teamIds ?? [],
        matchIds = Array.Empty<string>(),
        kickoffReminder = true,
        lineupAlerts = false,
    };

    private object With(params object[] players) => new
    {
        endpoint = _endpoint, keys = new { p256dh = ValidP256dh, auth = ValidAuth }, players, kickoffReminder = true, lineupAlerts = true,
    };

    private object Phone() => new
    {
        token = _token, language = "tr", teamIds = new[] { "432" }, matchIds = Array.Empty<string>(), kickoffReminder = true, lineupAlerts = true,
    };

    private static string Base64UrlOf(byte[] bytes) => Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private sealed record Made(Guid Id, string Secret);

    public sealed class PushFactory : MatchEndpointsTests.Factory
    {
        internal FakeVerifier Verifier { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            // No message to Firebase during tests.
            builder.ConfigureTestServices(services => services.AddSingleton<IPushTokenVerifier>(Verifier));
        }
    }

    internal sealed class FakeVerifier : IPushTokenVerifier
    {
        public List<(string Token, PushClaim Claim)> Sent { get; } = [];

        public PushOutcome Outcome { get; set; } = PushOutcome.Sent;

        public Task<PushOutcome> SendClaimAsync(string token, PushClaim claim, CancellationToken cancellationToken = default)
        {
            Sent.Add((token, claim));
            return Task.FromResult(Outcome);
        }
    }
}
