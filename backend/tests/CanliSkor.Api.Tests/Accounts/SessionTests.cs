using System.Net;
using System.Net.Http.Json;
using CanliSkor.Api.Security;
using CanliSkor.Infrastructure.Tests.Storage;

namespace CanliSkor.Api.Tests.Accounts;

/// <summary>What a session is, how long it lasts and how it ends.</summary>
public class SessionTests
{
    private const string Ada = "ada@example.org";

    [PostgresFact]
    public async Task The_cookie_is_locked_down_and_says_nothing()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);

        Assert.StartsWith("__Host-canliskor-session=", browser.SetCookie, StringComparison.Ordinal);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", browser.Session!);
        var attributes = browser.SetCookie!.Split("; ").Skip(1).Select(a => a.ToLowerInvariant()).Order().ToArray();
        Assert.Equal(["httponly", "path=/", "samesite=lax", "secure"], attributes);

        var remembered = site.Browser();
        using var answer = await remembered.LogInAsync(Ada, remember: true);
        Assert.Contains("expires=", remembered.SetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no-store", answer.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(remembered.Session!, await answer.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Signing_out_ends_the_session_on_the_server()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        var stolen = site.Browser();
        (stolen.Session, stolen.CsrfToken) = (browser.Session, browser.CsrfToken);
        Assert.True(await stolen.IsSignedInAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/api/auth/logout").AnswerAsync()).Status);

        Assert.Null(browser.Session);
        Assert.False(await browser.IsSignedInAsync());
        Assert.Equal((HttpStatusCode.Unauthorized, "signed_out"), await stolen.GetAsync("/api/me").AnswerAsync());
        // Once more does no harm.
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/api/auth/logout").AnswerAsync()).Status);
    }

    [PostgresFact]
    public async Task Signing_in_again_replaces_the_session_the_browser_had()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        var before = browser.Session;

        await browser.LogInAsync(Ada);

        Assert.NotEqual(before, browser.Session);
        Assert.Equal(1, (await browser.ReadAsync("/api/me/sessions")).GetArrayLength());
    }

    [PostgresFact]
    public async Task Signing_out_everywhere_leaves_no_session_and_no_link()
    {
        await using var site = await AccountSite.StartAsync();
        var phone = await site.SignedInAsync(Ada);
        var laptop = site.Browser();
        await laptop.LogInAsync(Ada, remember: true);

        Assert.Equal(HttpStatusCode.NoContent, (await phone.PostAsync("/api/auth/logout-all").AnswerAsync()).Status);

        Assert.False(await laptop.IsSignedInAsync());
        Assert.False(await phone.IsSignedInAsync());
        Assert.Equal(HttpStatusCode.OK, (await phone.LogInAsync(Ada).AnswerAsync()).Status);
    }

    [PostgresFact]
    public async Task A_session_ends_after_a_day_without_a_visit_and_after_a_week_in_any_case()
    {
        await using var site = await AccountSite.StartAsync();
        var idle = await site.SignedInAsync(Ada);
        var busy = site.Browser();
        await busy.LogInAsync(Ada);
        var remembered = site.Browser();
        await remembered.LogInAsync(Ada, remember: true);

        // Always just in time, for 161 of a week's 168 hours.
        for (var visit = 1; visit <= 7; visit++)
        {
            site.Time.Advance(TimeSpan.FromHours(23));
            Assert.True(await busy.IsSignedInAsync());
        }

        Assert.False(await idle.IsSignedInAsync());
        site.Time.Advance(TimeSpan.FromHours(8));
        Assert.False(await busy.IsSignedInAsync());
        Assert.True(await remembered.IsSignedInAsync());
        site.Time.Advance(TimeSpan.FromDays(23));
        Assert.False(await remembered.IsSignedInAsync());
    }

    [PostgresFact]
    public async Task A_visit_costs_no_write()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        const string version = "select xmin::text || ctid::text from user_sessions";
        var before = await site.Database.ScalarAsync(version);

        for (var i = 0; i < 5; i++)
        {
            await browser.ReadAsync("/api/me/bootstrap");
        }

        Assert.Equal(before, await site.Database.ScalarAsync(version));
        site.Time.Advance(TimeSpan.FromHours(2));
        await browser.ReadAsync("/api/me/bootstrap");
        Assert.NotEqual(before, await site.Database.ScalarAsync(version));
    }

    [PostgresFact]
    public async Task A_restart_signs_nobody_out()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);

        site.Restart();

        Assert.True(await browser.IsSignedInAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await browser.SendAsync(HttpMethod.Put, "/api/me/favorites/leagues/tur.1").AnswerAsync()).Status);
    }

    [PostgresFact]
    public async Task A_change_needs_the_pages_token_and_another_sites_page_gets_nowhere()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        var token = browser.CsrfToken;

        foreach (var wrong in new[] { null, "", new string('a', 43) })
        {
            browser.CsrfToken = wrong;
            Assert.Equal((HttpStatusCode.Forbidden, "csrf"), await browser.SendAsync(HttpMethod.Put, "/api/me/favorites/leagues/tur.1").AnswerAsync());
            Assert.Equal((HttpStatusCode.Forbidden, "csrf"), await browser.PostAsync("/api/auth/logout").AnswerAsync());
        }

        // The page can ask for it again, which another site's can't read.
        await browser.ReadAsync("/api/auth/csrf");
        Assert.Equal(token, browser.CsrfToken);
        using var elsewhere = await browser.SendAsync(HttpMethod.Put, "/api/me/favorites/leagues/tur.1", sentOrigin: "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, elsewhere.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.SendAsync(HttpMethod.Put, "/api/me/favorites/leagues/tur.1").AnswerAsync()).Status);
    }

    [PostgresFact]
    public async Task Only_so_many_sessions_and_the_oldest_goes_first()
    {
        await using var site = await AccountSite.StartAsync(("Accounts:MaxSessions", "2"));
        var first = await site.SignedInAsync(Ada);
        var others = new[] { site.Browser(), site.Browser() };
        foreach (var browser in others)
        {
            site.Time.Advance(TimeSpan.FromMinutes(1));
            await browser.LogInAsync(Ada);
        }

        Assert.False(await first.IsSignedInAsync());
        Assert.True(await others[0].IsSignedInAsync());
        Assert.True(await others[1].IsSignedInAsync());
    }
}
