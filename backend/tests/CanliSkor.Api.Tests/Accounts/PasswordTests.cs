using System.Net;
using System.Net.Http.Json;
using CanliSkor.Api.Security;
using CanliSkor.Infrastructure.Tests.Storage;

namespace CanliSkor.Api.Tests.Accounts;

/// <summary>New passwords, guesses, and the Android app's way of signing in.</summary>
public class PasswordTests
{
    private const string Ada = "ada@example.org";
    private const string Password = AccountSite.Password;

    [PostgresFact]
    public async Task Resetting_the_password_works_once_and_ends_every_session()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        await site.Browser().PostAsync("/api/auth/forgot-password", new { email = Ada, language = "tr" });
        var link = await site.Mails.LinkForAsync(Ada, count: 2);
        const string next = "another long password";

        Assert.Equal((HttpStatusCode.BadRequest, "password_too_short"), await ResetAsync("short").AnswerAsync());
        var both = await Task.WhenAll(ResetAsync(next).AnswerAsync(), ResetAsync(next).AnswerAsync());

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.BadRequest], both.Select(answer => answer.Status).Order());
        Assert.Equal((HttpStatusCode.BadRequest, "link_invalid"), await ResetAsync("a third password").AnswerAsync());
        Assert.False(await browser.IsSignedInAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await site.Browser().LogInAsync(Ada).AnswerAsync()).Status);
        Assert.Equal(HttpStatusCode.OK, (await site.Browser().LogInAsync(Ada, password: next).AnswerAsync()).Status);
        Assert.Contains("şifren değişti", (await site.Mails.LastForAsync(Ada, count: 3)).Subject, StringComparison.Ordinal);

        Task<HttpResponseMessage> ResetAsync(string password) =>
            site.Browser().PostAsync("/api/auth/reset-password", new { token = link, password, language = "tr" });
    }

    [PostgresFact]
    public async Task A_link_for_a_new_password_works_for_a_quarter_of_an_hour()
    {
        await using var site = await AccountSite.StartAsync();
        await site.SignedInAsync(Ada);
        await site.Browser().PostAsync("/api/auth/forgot-password", new { email = Ada });
        var link = await site.Mails.LinkForAsync(Ada, count: 2);

        site.Time.Advance(TimeSpan.FromMinutes(15));

        Assert.Equal((HttpStatusCode.BadRequest, "link_invalid"),
            await site.Browser().PostAsync("/api/auth/reset-password", new { token = link, password = "another long password" }).AnswerAsync());
        // Nor does one kind of link do the other's work.
        Assert.Equal((HttpStatusCode.BadRequest, "link_invalid"), await site.Browser().VerifyAsync(link).AnswerAsync());
    }

    [PostgresFact]
    public async Task Changing_the_password_takes_the_old_one_and_keeps_only_this_browser_signed_in()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada, remember: true);
        var other = site.Browser();
        await other.LogInAsync(Ada);
        var before = browser.Session;
        const string next = "another long password";

        Assert.Equal((HttpStatusCode.Forbidden, "wrong_password"),
            await browser.PostAsync("/api/auth/change-password", new { currentPassword = "not my password", newPassword = next }).AnswerAsync());
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("/api/auth/change-password", new { currentPassword = Password, newPassword = next }).AnswerAsync()).Status);

        Assert.NotEqual(before, browser.Session);
        Assert.Contains("expires=", browser.SetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.True(await browser.IsSignedInAsync());
        Assert.False(await other.IsSignedInAsync());
        Assert.Equal(1, (await browser.ReadAsync("/api/me/devices")).GetArrayLength());
        (browser.Session, browser.CsrfToken) = (before, null);
        Assert.False(await browser.IsSignedInAsync());
    }

    [PostgresFact]
    public async Task The_android_app_gets_its_session_in_the_answer_and_a_website_never_does()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        var app = site.App();

        using var answer = await app.LogInAsync(Ada, remember: true);

        Assert.Null(app.SetCookie);
        Assert.Null(app.CsrfToken);
        Assert.Equal(43, app.Session!.Length);
        Assert.Equal("https://localhost", Assert.Single(answer.Headers.GetValues("Access-Control-Allow-Origin")));
        // No token for changes: nobody but the app itself can send its header.
        Assert.Equal(HttpStatusCode.NoContent, (await app.SendAsync(HttpMethod.Put, "/api/me/favorites/teams/432", new { leagueCode = "tur.1" }).AnswerAsync()).Status);
        Assert.Equal(1, (await browser.ReadAsync("/api/me/favorites")).GetProperty("teams").GetArrayLength());

        // Seen from the browser as a device of its own, and ended from there.
        var phone = (await browser.ReadAsync("/api/me/sessions")).EnumerateArray().Single(s => s.GetProperty("platform").GetString() == "android");
        Assert.Equal("Android · CanlıSkor", phone.GetProperty("deviceName").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await browser.SendAsync(HttpMethod.Delete, $"/api/me/devices/{phone.GetProperty("deviceId").GetGuid()}").AnswerAsync()).Status);
        Assert.Equal((HttpStatusCode.Unauthorized, "signed_out"), await app.GetAsync("/api/me").AnswerAsync());

        // A changed password gives the app its new session the same way.
        await app.LogInAsync(Ada);
        var before = app.Session;
        Assert.Equal(HttpStatusCode.OK, (await app.PostAsync("/api/auth/change-password", new { currentPassword = Password, newPassword = "another long password" }).AnswerAsync()).Status);
        Assert.NotEqual(before, app.Session);
        Assert.True(await app.IsSignedInAsync());
    }

    [PostgresFact]
    public async Task Guessing_is_stopped_for_the_guesser_long_before_it_is_for_the_owner()
    {
        await using var site = await AccountSite.StartAsync();
        await site.SignedInAsync(Ada);
        var guesser = site.Browser();

        var answers = new List<(HttpStatusCode Status, string? Code)>();
        for (var i = 0; i < PasswordAttempts.PerVisitor + 2; i++)
        {
            answers.Add(await guesser.LogInAsync(Ada, password: $"wrong password {i}").AnswerAsync());
        }

        Assert.All(answers.Take(PasswordAttempts.PerVisitor), answer => Assert.Equal(HttpStatusCode.Unauthorized, answer.Status));
        Assert.All(answers.Skip(PasswordAttempts.PerVisitor), answer => Assert.Equal(HttpStatusCode.TooManyRequests, answer.Status));
        Assert.Equal(HttpStatusCode.OK, (await site.Browser().LogInAsync(Ada).AnswerAsync()).Status);
    }

    [PostgresFact]
    public async Task Guesses_from_many_addresses_are_stopped_too_and_nobody_learns_whose_account_it_is()
    {
        await using var site = await AccountSite.StartAsync();

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < PasswordAttempts.PerAccount + 1; i++)
        {
            codes.Add((await site.Browser().LogInAsync("nobody@example.org", "-").AnswerAsync()).Status);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, codes[^2]);
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);
    }
}
