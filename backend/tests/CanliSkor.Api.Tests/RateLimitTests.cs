using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;

namespace CanliSkor.Api.Tests;

public class RateLimitTests
{
    private const int PushLimit = 30;

    [Fact]
    public async Task On_render_each_visitor_has_a_limit_of_their_own()
    {
        using var factory = new MatchEndpointsTests.Factory();
        using var client = factory.WithWebHostBuilder(b => b.UseSetting("RENDER", "true")).CreateClient();

        for (var i = 0; i < PushLimit; i++)
        {
            // The proxy in between is another one each time, and so is what the visitor claims.
            Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(client, "198.51.100.7", forwardedFor: $"203.0.113.{i}"));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await SendAsync(client, "198.51.100.7", forwardedFor: "203.0.113.99"));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(client, "198.51.100.8", forwardedFor: "203.0.113.99"));
    }

    [Fact]
    public async Task Addresses_of_one_ipv6_network_share_a_limit()
    {
        using var factory = new MatchEndpointsTests.Factory();
        using var client = factory.WithWebHostBuilder(b => b.UseSetting("RENDER", "true")).CreateClient();

        for (var i = 0; i < PushLimit; i++)
        {
            await SendAsync(client, $"2001:db8:1:2::{i + 1:x}");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await SendAsync(client, "2001:db8:1:2:ffff::1"));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(client, "2001:db8:1:3::1"));
    }

    [Fact]
    public async Task Elsewhere_the_cloudflare_header_counts_for_nothing()
    {
        using var factory = new MatchEndpointsTests.Factory();
        using var client = factory.WithWebHostBuilder(b => b.UseSetting("RENDER", "false")).CreateClient();

        for (var i = 0; i < PushLimit; i++)
        {
            await SendAsync(client, $"198.51.100.{i}");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, await SendAsync(client, "198.51.100.200"));
    }

    /// <summary>A registration that is refused as invalid (400) unless the limit refuses it first (429).</summary>
    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string visitor, string? forwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/push/subscription")
        {
            Content = JsonContent.Create(new { endpoint = "https://example.org/x" }),
        };
        request.Headers.Add("CF-Connecting-IP", visitor);
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }
}
