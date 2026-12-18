using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CanliSkor.Core.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace CanliSkor.Api.Tests;

public class PushEndpointsTests(MatchEndpointsTests.Factory factory) : IClassFixture<MatchEndpointsTests.Factory>
{
    private const string Endpoint = "https://fcm.googleapis.com/fcm/send/abc";

    // Valid Web Push keys: 65-byte uncompressed P-256 point (starts with 0x04) and 16-byte auth secret in base64url.
    private static readonly string ValidP256dh = Convert.ToBase64String([0x04, .. Enumerable.Range(1, 64).Select(i => (byte)i)])
        .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static readonly string ValidAuth = Convert.ToBase64String(Enumerable.Range(1, 16).Select(i => (byte)i).ToArray())
        .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private readonly HttpClient _client = factory.CreateClient();
    private readonly PushSubscriberRegistry _registry = factory.Services.GetRequiredService<PushSubscriberRegistry>();

    [Fact]
    public async Task Key_is_a_public_key_browsers_can_subscribe_with()
    {
        using var json = JsonDocument.Parse(await _client.GetStringAsync("/api/push/key"));

        // 65 bytes in base64url.
        Assert.Equal(87, json.RootElement.GetProperty("publicKey").GetString()!.Length);
    }

    [Fact]
    public async Task Subscribing_registers_the_browser_and_subscribing_again_updates_it()
    {
        var first = await _client.PutAsJsonAsync("/api/push/subscription", Registration(teamIds: ["432"]));
        var second = await _client.PutAsJsonAsync("/api/push/subscription", Registration(teamIds: ["432", "436"], language: "tr"));

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        var subscriber = Assert.Single(_registry.All(), s => s.Endpoint == Endpoint);
        Assert.Equal(["432", "436"], subscriber.TeamIds.Order());
        Assert.Equal("tr", subscriber.Language);
        Assert.True(subscriber.KickoffReminder);
        Assert.False(subscriber.LineupAlerts);
    }

    [Fact]
    public async Task Unsubscribing_forgets_the_browser()
    {
        const string endpoint = "https://fcm.googleapis.com/fcm/send/leaving";
        await _client.PutAsJsonAsync("/api/push/subscription", Registration(endpoint: endpoint));

        var response = await _client.DeleteAsync($"/api/push/subscription?endpoint={Uri.EscapeDataString(endpoint)}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.DoesNotContain(_registry.All(), s => s.Endpoint == endpoint);
    }

    [Theory]
    [InlineData("https://example.org/push")]
    [InlineData("http://localhost:5272/health")]
    [InlineData("")]
    public async Task An_endpoint_that_is_no_push_service_is_refused(string endpoint)
    {
        var response = await _client.PutAsJsonAsync("/api/push/subscription", Registration(endpoint: endpoint));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_android_app_registers_with_its_firebase_token_instead_of_a_subscription()
    {
        const string token = "dYv3example-token_0123456789:APA91bExampleExampleExample";

        var response = await _client.PutAsJsonAsync("/api/push/subscription",
            new { token, language = "tr", teamIds = new[] { "432" }, matchIds = Array.Empty<string>(), kickoffReminder = true, lineupAlerts = true });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var subscriber = Assert.Single(_registry.All(), s => s.Endpoint == token);
        Assert.Equal(PushChannel.Fcm, subscriber.Channel);
        Assert.Equal(["432"], subscriber.TeamIds);

        await _client.DeleteAsync($"/api/push/subscription?endpoint={Uri.EscapeDataString(token)}");
        Assert.DoesNotContain(_registry.All(), s => s.Endpoint == token);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("https://example.org/a-url-is-not-a-token-however-long-it-is")]
    public async Task A_token_that_is_no_firebase_token_is_refused(string token)
    {
        var response = await _client.PutAsJsonAsync("/api/push/subscription", new { token, kickoffReminder = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_subscription_without_keys_is_refused()
    {
        var response = await _client.PutAsJsonAsync("/api/push/subscription", new { endpoint = Endpoint, kickoffReminder = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_device_that_subscribes_at_a_new_address_is_kept_once()
    {
        const string first = "https://web.push.apple.com/device-first";
        const string second = "https://web.push.apple.com/device-second";
        var device = Guid.NewGuid().ToString();

        await _client.PutAsJsonAsync("/api/push/subscription", Registration(endpoint: first, deviceId: device));
        await _client.PutAsJsonAsync("/api/push/subscription", Registration(endpoint: second, deviceId: device));

        var subscriber = Assert.Single(_registry.All(), s => s.DeviceId == device);
        Assert.Equal(second, subscriber.Endpoint);
    }

    [Fact]
    public async Task Muted_matches_are_kept_with_the_subscriber()
    {
        const string endpoint = "https://web.push.apple.com/muting";

        await _client.PutAsJsonAsync("/api/push/subscription", new
        {
            endpoint,
            keys = new { p256dh = ValidP256dh, auth = ValidAuth },
            teamIds = new[] { "436" },
            mutedMatchIds = new[] { "401888259" },
            kickoffReminder = true,
            lineupAlerts = true,
        });

        Assert.Equal(["401888259"], Assert.Single(_registry.All(), s => s.Endpoint == endpoint).Muted);
    }

    [Fact]
    public async Task A_device_id_that_is_no_id_is_left_out()
    {
        const string endpoint = "https://web.push.apple.com/odd-device-id";

        var response = await _client.PutAsJsonAsync("/api/push/subscription", Registration(endpoint: endpoint, deviceId: "<script>"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(Assert.Single(_registry.All(), s => s.Endpoint == endpoint).DeviceId);
    }

    [Fact]
    public async Task A_subscription_with_malformed_keys_or_non_numeric_ids_is_refused()
    {
        var badKeys = await _client.PutAsJsonAsync("/api/push/subscription", new
        {
            endpoint = Endpoint,
            keys = new { p256dh = "short", auth = "short" },
            kickoffReminder = true,
        });
        Assert.Equal(HttpStatusCode.BadRequest, badKeys.StatusCode);

        var badIds = await _client.PutAsJsonAsync("/api/push/subscription", Registration(teamIds: ["not-a-number"]));
        Assert.Equal(HttpStatusCode.BadRequest, badIds.StatusCode);
    }

    [Fact]
    public async Task Responses_include_security_headers()
    {
        var response = await _client.GetAsync("/api/push/key");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("strict-origin-when-cross-origin", response.Headers.GetValues("Referrer-Policy").Single());
    }

    private static object Registration(string endpoint = Endpoint, string[]? teamIds = null, string language = "en", string? deviceId = null) => new
    {
        endpoint,
        deviceId,
        keys = new { p256dh = ValidP256dh, auth = ValidAuth },
        language,
        teamIds = teamIds ?? [],
        matchIds = Array.Empty<string>(),
        kickoffReminder = true,
        lineupAlerts = false,
    };
}
