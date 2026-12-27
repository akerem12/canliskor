using System.Net;
using System.Text.RegularExpressions;
using CanliSkor.Api.Security;
using Microsoft.AspNetCore.Hosting;

namespace CanliSkor.Api.Tests;

public sealed class SecurityHeadersTests(SecurityHeadersTests.PageFactory factory) : IClassFixture<SecurityHeadersTests.PageFactory>
{
    private const string Csp = "Content-Security-Policy";

    // As on a Windows checkout, where a line ends in two characters. The browser hashes it with one.
    private const string Script = "\r\n  document.documentElement.dataset.theme = 'light'\r\n";

    [Theory]
    [InlineData("/")]
    [InlineData("/api/push/key")]
    [InlineData("/api/leagues/xyz/standings")]
    public async Task Every_answer_carries_them(string url)
    {
        using var response = await factory.CreateClient().GetAsync(url);

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("strict-origin-when-cross-origin", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("camera=()", response.Headers.GetValues("Permissions-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues(Csp).Single());
    }

    [Fact]
    public async Task The_page_runs_its_own_scripts_and_no_others()
    {
        var policy = await PolicyAsync(factory.CreateClient(), "/");

        // The hash of the page's one inline script, worked out independently (LF line ends).
        Assert.Equal(["'self'", $"'{SecurityHeaders.HashOf("\n  document.documentElement.dataset.theme = 'light'\n")}'"], policy["script-src"]);
        Assert.Equal(["'none'"], policy["object-src"]);
        Assert.Equal(["'none'"], policy["base-uri"]);
        Assert.DoesNotContain(policy.Values.SelectMany(v => v), source => source is "'unsafe-inline'" or "'unsafe-eval'" or "*" or "https:" or "http:");
    }

    [Fact]
    public async Task What_the_page_needs_is_allowed()
    {
        var policy = await PolicyAsync(factory.CreateClient(), "/");

        // The typefaces come from the site itself.
        Assert.Equal(["'self'"], policy["style-src"]);
        Assert.Equal(["'self'"], policy["font-src"]);
        Assert.Contains("https://a.espncdn.com", policy["img-src"]);
        Assert.Contains("https://media.formula1.com", policy["img-src"]);
        // Wikimedia hands out its small versions from an address of their own.
        Assert.Contains("https://thumb.wikimedia.org", policy["img-src"]);
        Assert.Contains("ws://localhost", policy["connect-src"]);
        Assert.Equal(["'self'"], policy["worker-src"]);
    }

    [Fact]
    public async Task Data_may_do_nothing_at_all()
    {
        var policy = await PolicyAsync(factory.CreateClient(), "/api/leagues");

        Assert.Equal(["'none'"], policy["default-src"]);
        Assert.DoesNotContain("script-src", policy.Keys);
    }

    [Fact]
    public async Task A_change_can_be_tried_out_without_blocking_anything()
    {
        using var client = factory.WithWebHostBuilder(b => b.UseSetting("Security:CspReportOnly", "true")).CreateClient();

        using var response = await client.GetAsync("/");

        Assert.False(response.Headers.Contains(Csp));
        Assert.Contains("script-src", response.Headers.GetValues($"{Csp}-Report-Only").Single());
    }

    [Theory]
    [InlineData("10.12.0.7", "https", true)]
    [InlineData("10.12.0.7", "http", false)]
    // Not a proxy of ours: what it says about https doesn't count.
    [InlineData("192.0.2.44", "https", false)]
    public async Task Behind_the_proxy_browsers_are_told_to_stay_on_https(string peer, string scheme, bool told)
    {
        // Not "localhost", which is always left out.
        using var client = factory.WithWebHostBuilder(b => b.UseEnvironment("Production")).CreateClient(new() { BaseAddress = new Uri("http://canliskor.test") });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add(TestPeer.Header, peer);
        request.Headers.Add("X-Forwarded-Proto", scheme);

        using var response = await client.SendAsync(request);

        Assert.Equal(told, response.Headers.Contains("Strict-Transport-Security"));
        Assert.Equal(told, response.Headers.GetValues(Csp).Single().Contains("wss://canliskor.test"));
    }

    [Fact]
    public async Task An_error_gives_nothing_away()
    {
        using var client = factory.WithWebHostBuilder(b => b.UseEnvironment("Production")).CreateClient();

        // A body that isn't JSON makes the binding fail.
        using var response = await client.PostAsync("/api/push/subscriptions", new StringContent("{oops", System.Text.Encoding.UTF8, "application/json"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("Exception", body);
        Assert.DoesNotContain("   at ", body);
    }

    /// <summary>The real page: whatever inline script it gets, the policy must allow it.</summary>
    [Fact]
    public void The_real_page_has_inline_scripts_the_policy_can_find()
    {
        var page = File.ReadAllText(Path.Combine(Root(), "frontend", "index.html"));

        Assert.Single(Regex.Matches(page, @"<script>.*?</script>", RegexOptions.Singleline));
        // Handlers in attributes and style attributes have no hash and would be blocked.
        Assert.DoesNotMatch(@"\son[a-z]+\s*=", page);
        Assert.DoesNotMatch(@"\sstyle\s*=", page);
    }

    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "render.yaml")))
        {
            folder = folder.Parent;
        }

        return folder.FullName;
    }

    private static async Task<Dictionary<string, string[]>> PolicyAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        return response.Headers.GetValues(Csp).Single().Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(directive => directive.Split(' '))
            .ToDictionary(parts => parts[0], parts => parts[1..]);
    }

    public sealed class PageFactory : MatchEndpointsTests.Factory
    {
        private readonly string _webRoot = Directory.CreateTempSubdirectory("canliskor-csp-").FullName;

        public PageFactory() => File.WriteAllText(
            Path.Combine(_webRoot, "index.html"),
            $"<!doctype html><script>{Script}</script><script type=\"module\" src=\"/assets/index.js\"></script><div id=\"root\"></div>");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseWebRoot(_webRoot);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (Directory.Exists(_webRoot))
            {
                Directory.Delete(_webRoot, recursive: true);
            }
        }
    }
}
