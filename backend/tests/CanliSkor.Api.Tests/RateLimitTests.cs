using System.Net;
using System.Net.Http.Json;
using CanliSkor.Api.Security;
using Microsoft.AspNetCore.Hosting;

namespace CanliSkor.Api.Tests;

public class RateLimitTests
{
    private const string InsideRender = "10.12.0.7";

    [Fact]
    public async Task On_render_each_visitor_has_a_limit_of_their_own()
    {
        using var factory = new MatchEndpointsTests.Factory();
        using var client = Client(factory, onRender: true);

        for (var i = 0; i < RateLimits.PushesPerMinute; i++)
        {
            // The proxy in between is another one each time, and so is what the visitor claims.
            Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(client, "198.51.100.7", peer: $"10.12.0.{i}", forwardedFor: $"203.0.113.{i}"));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await ChangeAsync(client, "198.51.100.7", InsideRender, forwardedFor: "203.0.113.99"));
        Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(client, "198.51.100.8", InsideRender, forwardedFor: "203.0.113.99"));
    }

    [Fact]
    public async Task Addresses_of_one_ipv6_network_share_a_limit()
    {
        using var factory = new MatchEndpointsTests.Factory();
        using var client = Client(factory, onRender: true);

        for (var i = 0; i < RateLimits.PushesPerMinute; i++)
        {
            await ChangeAsync(client, $"2001:db8:1:2::{i + 1:x}", InsideRender);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await ChangeAsync(client, "2001:db8:1:2:ffff::1", InsideRender));
        Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(client, "2001:db8:1:3::1", InsideRender));
    }

    [Theory]
    // Not on Render, whoever is connected.
    [InlineData(false, InsideRender)]
    // On Render, but the connection comes from the internet: not Render's proxy, so the header is made up.
    [InlineData(true, "192.0.2.44")]
    [InlineData(true, "2001:db8:9::1")]
    public async Task Where_it_can_be_made_up_the_cloudflare_header_counts_for_nothing(bool onRender, string peer)
    {
        using var factory = new MatchEndpointsTests.Factory();
        using var client = Client(factory, onRender);

        for (var i = 0; i < RateLimits.PushesPerMinute; i++)
        {
            await ChangeAsync(client, $"198.51.100.{i}", peer);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await ChangeAsync(client, "198.51.100.200", peer));
        // Somebody at another address isn't held back by it.
        Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(client, "198.51.100.200", "192.0.2.45"));
    }

    [Fact]
    public async Task A_proxy_with_a_public_address_can_be_made_known()
    {
        using var factory = new MatchEndpointsTests.Factory();
        using var client = factory.WithWebHostBuilder(b => b.UseSetting("RENDER", "true").UseSetting("Proxy:KnownNetworks:0", "192.0.2.0/24")).CreateClient();

        for (var i = 0; i < RateLimits.PushesPerMinute; i++)
        {
            await ChangeAsync(client, "198.51.100.7", "192.0.2.44");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await ChangeAsync(client, "198.51.100.7", "192.0.2.44"));
        Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(client, "198.51.100.8", "192.0.2.44"));
    }

    [Theory]
    [InlineData("/api/leagues", RateLimits.ReadsPerMinute)]
    [InlineData("/api/competitions", RateLimits.ReadsPerMinute)]
    [InlineData("/api/matches", RateLimits.ReadsPerMinute)]
    [InlineData("/api/matches/live", RateLimits.ReadsPerMinute)]
    [InlineData("/api/push/key", RateLimits.ReadsPerMinute)]
    [InlineData("/api/matches?date=2026-10-08", RateLimits.OnDemandPerMinute)]
    [InlineData("/api/leagues/tur.1/standings", RateLimits.OnDemandPerMinute)]
    [InlineData("/api/players", RateLimits.PlayersPerMinute)]
    public async Task Every_endpoint_has_a_limit_that_fits_what_it_costs(string url, int limit)
    {
        using var factory = new MatchEndpointsTests.Factory();
        using var client = factory.CreateClient();

        for (var i = 0; i < limit; i++)
        {
            using var allowed = await AskAsync();
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var refused = await AskAsync();
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);

        // The health check never is refused: Render would take the site for dead.
        using var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        // Players are asked for with a list, as it can be too long for an address.
        Task<HttpResponseMessage> AskAsync() =>
            url == "/api/players" ? client.PostAsJsonAsync(url, new { players = Array.Empty<object>() }) : client.GetAsync(url);
    }

    [Fact]
    public async Task New_subscriptions_have_a_tighter_limit_than_changes()
    {
        using var factory = new MatchEndpointsTests.Factory();
        using var client = factory.CreateClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i <= RateLimits.PushRegistrationsPerMinute; i++)
        {
            using var response = await client.PostAsJsonAsync("/api/push/subscriptions", new { endpoint = "https://example.org/x" });
            statuses.Add(response.StatusCode);
        }

        Assert.Equal(RateLimits.PushRegistrationsPerMinute, statuses.Count(s => s == HttpStatusCode.BadRequest));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
        Assert.Equal(HttpStatusCode.BadRequest, await ChangeAsync(client, "198.51.100.7", InsideRender));
    }

    private static HttpClient Client(MatchEndpointsTests.Factory factory, bool onRender) =>
        factory.WithWebHostBuilder(b => b.UseSetting("RENDER", onRender ? "true" : "false")).CreateClient();

    /// <summary>A change that is refused as invalid (400) unless the limit refuses it first (429).</summary>
    private static async Task<HttpStatusCode> ChangeAsync(HttpClient client, string visitor, string peer, string? forwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/push/subscriptions/{Guid.NewGuid()}")
        {
            Content = JsonContent.Create(new { endpoint = "https://example.org/x" }),
        };
        request.Headers.Add(TestPeer.Header, peer);
        request.Headers.Add("CF-Connecting-IP", visitor);
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }
}
