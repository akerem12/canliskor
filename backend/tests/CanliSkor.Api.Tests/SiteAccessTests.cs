using System.Net;
using CanliSkor.Api.Hubs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

namespace CanliSkor.Api.Tests;

/// <summary>Who may use the site from where: the names it answers to, the Android app's origin, other sites' pages.</summary>
public sealed class SiteAccessTests(MatchEndpointsTests.Factory factory) : IClassFixture<MatchEndpointsTests.Factory>
{
    private const string Negotiate = $"{LiveScoresHub.Path}/negotiate?negotiateVersion=1";
    private const string AnySubscription = "/api/push/subscriptions/6f1c2f0e-0000-4000-8000-000000000000";

    private readonly HttpClient _client = factory.CreateClient();

    // CORS

    [Theory]
    [InlineData("https://localhost")]
    [InlineData("http://localhost")]
    [InlineData("capacitor://localhost")]
    public async Task While_developing_the_app_may_read_the_api_from_every_platform(string origin)
    {
        using var response = await SendAsync(_client, HttpMethod.Get, "/api/leagues", origin);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Theory]
    [InlineData("https://localhost", true)]
    [InlineData("http://localhost", false)]
    [InlineData("capacitor://localhost", false)]
    public async Task In_production_only_the_published_app_may(string origin, bool allowed)
    {
        using var client = Production().CreateClient();

        using var response = await SendAsync(client, HttpMethod.Get, "/api/leagues", origin);

        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("https://localhost.example.com")]
    [InlineData("https://localhost:8443")]
    [InlineData("null")]
    public async Task Other_sites_may_not(string origin)
    {
        using var response = await SendAsync(_client, HttpMethod.Get, "/api/leagues", origin);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("PATCH")]
    public async Task The_app_is_allowed_what_it_sends_and_nothing_else(string method)
    {
        using var preflight = await PreflightAsync(AnySubscription, method, "content-type,x-push-secret");
        using var otherHeader = await PreflightAsync(AnySubscription, method, "x-anything");
        using var otherMethod = await PreflightAsync(AnySubscription, "TRACE", "content-type");

        Assert.Contains(method, Assert.Single(preflight.Headers.GetValues("Access-Control-Allow-Methods")));
        Assert.Contains("X-Push-Secret", Assert.Single(preflight.Headers.GetValues("Access-Control-Allow-Headers")));
        Assert.DoesNotContain("x-anything", string.Join(',', otherHeader.Headers.TryGetValues("Access-Control-Allow-Headers", out var headers) ? headers : []));
        Assert.DoesNotContain("TRACE", string.Join(',', otherMethod.Headers.TryGetValues("Access-Control-Allow-Methods", out var methods) ? methods : []));
    }

    [Fact]
    public async Task The_app_is_allowed_to_connect_to_the_hub()
    {
        // What the browser asks before SignalR's first request, which carries headers of its own. Older apps send it
        // "with credentials".
        using var response = await PreflightAsync($"{LiveScoresHub.Path}/negotiate", "POST", "x-requested-with,x-signalr-user-agent");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("https://localhost", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Contains("POST", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Methods")));
        Assert.Equal("true", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Credentials")));
    }

    // Requests another site's page sends

    [Theory]
    [InlineData("POST", Negotiate)]
    [InlineData("POST", "/api/push/subscriptions")]
    [InlineData("PUT", AnySubscription)]
    [InlineData("DELETE", AnySubscription)]
    public async Task Another_sites_page_changes_nothing_and_does_not_connect(string method, string url)
    {
        foreach (var origin in new[] { "https://example.com", "null", "https://localhost.example.com", "http://localhost:9999" })
        {
            using var response = await SendAsync(_client, new HttpMethod(method), url, origin);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("http://localhost")] // the site itself, as the test server is called
    [InlineData("https://localhost")] // the app
    [InlineData(null)] // no browser
    public async Task The_site_and_the_app_do(string? origin)
    {
        using var connecting = await SendAsync(_client, HttpMethod.Post, Negotiate, origin);
        using var removing = await SendAsync(_client, HttpMethod.Delete, AnySubscription, origin);

        Assert.Equal(HttpStatusCode.OK, connecting.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, removing.StatusCode);
    }

    [Theory]
    [InlineData("https://example.com", false)]
    [InlineData("http://localhost", true)]
    [InlineData("https://localhost", true)]
    public async Task A_websocket_is_opened_for_our_own_pages_only(string origin, bool allowed)
    {
        var sockets = factory.Server.CreateWebSocketClient();
        sockets.ConfigureRequest = request => request.Headers.Origin = origin;
        var address = new Uri($"ws://localhost{LiveScoresHub.Path}");

        if (allowed)
        {
            using var socket = await sockets.ConnectAsync(address, CancellationToken.None);
            Assert.Equal(System.Net.WebSockets.WebSocketState.Open, socket.State);
        }
        else
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => sockets.ConnectAsync(address, CancellationToken.None));
            Assert.Contains("403", refused.Message);
        }
    }

    // Names

    [Theory]
    [InlineData("canliskor.onrender.com", "/api/leagues", HttpStatusCode.OK)]
    [InlineData("skor.example.org", "/api/leagues", HttpStatusCode.OK)]
    [InlineData("attacker.example", "/api/leagues", HttpStatusCode.BadRequest)]
    [InlineData("canliskor.onrender.com.attacker.example", "/", HttpStatusCode.BadRequest)]
    // Whatever Render's health check calls us, the answer must be "healthy".
    [InlineData("10.1.2.3", "/health", HttpStatusCode.OK)]
    public async Task On_render_the_site_answers_to_its_own_names_only(string host, string url, HttpStatusCode expected)
    {
        using var client = factory.WithWebHostBuilder(b => b
            .UseSetting("RENDER_EXTERNAL_HOSTNAME", "canliskor.onrender.com")
            .UseSetting("Site:Hosts:0", "skor.example.org")).CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Host = host;

        using var response = await client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Production() =>
        factory.WithWebHostBuilder(b => b.UseEnvironment("Production"));

    private async Task<HttpResponseMessage> PreflightAsync(string url, string method, string headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, url);
        request.Headers.Add("Origin", "https://localhost");
        request.Headers.Add("Access-Control-Request-Method", method);
        request.Headers.Add("Access-Control-Request-Headers", headers);
        return await _client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string? origin)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add(TestPeer.Header, TestPeer.Someone());
        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        return await client.SendAsync(request);
    }
}
