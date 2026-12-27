using System.Net;
using System.Net.Http.Json;
using CanliSkor.Api.Security;
using CanliSkor.Core.Accounts;
using CanliSkor.Infrastructure.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace CanliSkor.Api.Tests.Accounts;

/// <summary>Opening an account and confirming the address, over HTTP and on a real PostgreSQL.</summary>
public class RegistrationTests
{
    private const string Ada = "ada@example.org";
    private const string Password = AccountSite.Password;

    [PostgresFact]
    public async Task Registering_confirming_and_signing_in()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = site.Browser();

        Assert.Equal((HttpStatusCode.Accepted, null), await browser.PostAsync("/api/auth/register", Answers.Registration(Ada)).AnswerAsync());
        Assert.Null(browser.Session);
        Assert.Equal((HttpStatusCode.Forbidden, "email_unverified"), await browser.LogInAsync(Ada).AnswerAsync());

        var link = await site.Mails.LinkForAsync(Ada);
        Assert.Contains("https://scores.test/?view=account&page=verify#token=", (await site.Mails.LastForAsync(Ada)).Text, StringComparison.Ordinal);
        Assert.Equal((HttpStatusCode.OK, null), await browser.VerifyAsync(link).AnswerAsync());
        Assert.True(await browser.IsSignedInAsync());

        // Once only, and from now on the password does it.
        Assert.Equal((HttpStatusCode.BadRequest, "link_invalid"), await site.Browser().VerifyAsync(link).AnswerAsync());
        var other = site.Browser();
        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_credentials"), await other.LogInAsync(Ada, password: "wrong horse battery").AnswerAsync());
        Assert.Null(other.Session);
        Assert.Equal((HttpStatusCode.OK, null), await other.LogInAsync("ADA@example.org").AnswerAsync());
        Assert.Equal(Ada, (await other.ReadAsync("/api/me")).GetProperty("email").GetString());
    }

    [PostgresFact]
    public async Task The_database_and_the_log_hold_no_password_no_session_and_no_link()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        var link = await site.Mails.LinkForAsync(Ada);

        var everything = "";
        foreach (var table in new[] { "users", "user_sessions", "auth_tokens", "devices" })
        {
            everything += await site.Database.ScalarAsync($"select string_agg(t::text, ' ') from {table} t");
        }

        Assert.Contains("$argon2id$v=19$m=19456,t=2,p=1$", everything, StringComparison.Ordinal);
        foreach (var secret in new[] { Password, browser.Session!, link })
        {
            Assert.DoesNotContain(secret, everything, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, site.Log.All, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Ada, site.Log.All, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Whoever_asks_is_never_told_whether_an_address_has_an_account()
    {
        await using var site = await AccountSite.StartAsync();
        await site.SignedInAsync(Ada);
        site.Time.Advance(TimeSpan.FromMinutes(2));

        foreach (var path in new[] { "register", "forgot-password", "resend-verification" })
        {
            var answers = new List<string>();
            foreach (var email in new[] { Ada, "nobody@example.org" })
            {
                using var response = await site.Browser().PostAsync($"/api/auth/{path}", new { email, password = Password, language = "en" });
                answers.Add($"{response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            }

            Assert.Equal(answers[0], answers[1]);
            site.Time.Advance(TimeSpan.FromMinutes(2));
        }

        Assert.Equal(await site.Browser().LogInAsync(Ada, password: "wrong horse battery").AnswerAsync(), await site.Browser().LogInAsync("none@example.org").AnswerAsync());

        // The mailbox is told. Registering doesn't touch the account that is there.
        Assert.Contains(site.Mails.All, mail => mail.To == Ada && mail.Subject.Contains("already have an account", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.OK, (await site.Browser().LogInAsync(Ada).AnswerAsync()).Status);
    }

    [PostgresFact]
    public async Task Two_registering_the_same_address_at_once_make_one_account()
    {
        await using var site = await AccountSite.StartAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => site.Browser().PostAsync("/api/auth/register", Answers.Registration(Ada)).AnswerAsync()));

        Assert.All(answers, answer => Assert.Equal((HttpStatusCode.Accepted, null), answer));
        Assert.Equal(1L, await site.Database.ScalarAsync("select count(*) from users"));
        Assert.Equal(1L, await site.Database.ScalarAsync("select count(*) from auth_tokens"));
        Assert.Equal((HttpStatusCode.OK, null), await site.Browser().VerifyAsync(await site.Mails.LinkForAsync(Ada)).AnswerAsync());
    }

    /// <summary>Straight at the database, where nothing before it spreads the requests out.</summary>
    [PostgresFact]
    public async Task However_many_ask_at_once_the_limits_on_links_hold()
    {
        await using var site = await AccountSite.StartAsync();
        await site.Browser().PostAsync("/api/auth/register", Answers.Registration(Ada));
        var store = site.Server.Services.GetRequiredService<IAccountStore>();
        var address = (string)(await site.Database.ScalarAsync("select normalized_email from users"))!;
        var now = site.Time.GetUtcNow();

        // Between two mails there is a pause.
        for (var round = 1; round <= 10; round++)
        {
            now += TimeSpan.FromMinutes(2);
            Assert.Equal(1, await MadeAtOnceAsync(TimeSpan.FromMinutes(1), perDay: 1000));
        }

        // And there are only so many a day: eleven so far.
        Assert.Equal(4, await MadeAtOnceAsync(TimeSpan.Zero, perDay: 15));

        async Task<int> MadeAtOnceAsync(TimeSpan cooldown, int perDay)
        {
            var links = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => store.AddLinkAsync(
                new NewLink(address, LinkPurpose.VerifyEmail, Guid.NewGuid().ToString("N"), now, now.AddDays(1), cooldown, perDay)))));
            return links.Count(to => to is not null);
        }
    }

    [PostgresFact]
    public async Task Confirming_takes_the_password_too_so_a_stranger_gains_nothing()
    {
        await using var site = await AccountSite.StartAsync();
        await site.Browser().PostAsync("/api/auth/register", new { email = Ada, password = "the stranger's password" });
        var strangers = await site.Mails.LinkForAsync(Ada);

        Assert.Equal((HttpStatusCode.Unauthorized, "invalid_credentials"), await site.Browser().VerifyAsync(strangers).AnswerAsync());

        // The owner registers: their password counts now, and the link from before is void.
        site.Time.Advance(TimeSpan.FromMinutes(2));
        await site.Browser().PostAsync("/api/auth/register", Answers.Registration(Ada));
        var owners = await site.Mails.LinkForAsync(Ada, count: 2);
        Assert.Equal((HttpStatusCode.BadRequest, "link_invalid"), await site.Browser().VerifyAsync(strangers, "the stranger's password").AnswerAsync());
        Assert.Equal((HttpStatusCode.OK, null), await site.Browser().VerifyAsync(owners).AnswerAsync());
    }

    [PostgresFact]
    public async Task A_link_to_confirm_works_for_a_day_and_another_can_be_asked_for()
    {
        await using var site = await AccountSite.StartAsync();
        await site.Browser().PostAsync("/api/auth/register", Answers.Registration(Ada));
        var link = await site.Mails.LinkForAsync(Ada);

        site.Time.Advance(TimeSpan.FromHours(24) + TimeSpan.FromSeconds(1));
        Assert.Equal((HttpStatusCode.BadRequest, "link_invalid"), await site.Browser().VerifyAsync(link).AnswerAsync());

        Assert.Equal(HttpStatusCode.Accepted, (await site.Browser().PostAsync("/api/auth/resend-verification", new { email = Ada }).AnswerAsync()).Status);
        Assert.Equal((HttpStatusCode.OK, null), await site.Browser().VerifyAsync(await site.Mails.LinkForAsync(Ada, count: 2)).AnswerAsync());
    }

    [PostgresFact]
    public async Task Nobodys_mailbox_can_be_filled()
    {
        await using var site = await AccountSite.StartAsync(("Accounts:MailsPerAccountPerDay", "3"));
        await site.Browser().PostAsync("/api/auth/register", Answers.Registration(Ada));

        // At once: too soon. Later: up to three a day, whatever kind.
        await site.Browser().PostAsync("/api/auth/resend-verification", new { email = Ada });
        for (var i = 0; i < 5; i++)
        {
            site.Time.Advance(TimeSpan.FromMinutes(5));
            Assert.Equal(HttpStatusCode.Accepted, (await site.Browser().PostAsync("/api/auth/forgot-password", new { email = Ada }).AnswerAsync()).Status);
        }

        Assert.Equal(3L, await site.Database.ScalarAsync("select count(*) from auth_tokens"));
        await site.Mails.LastForAsync(Ada, count: 3);
        Assert.Equal(3, site.Mails.All.Count);
    }

    [PostgresFact]
    public async Task When_the_day_is_full_everybody_is_told_that_mails_are_not_possible()
    {
        await using var site = await AccountSite.StartAsync(("Accounts:MailsPerDay", "1"));
        await site.Browser().PostAsync("/api/auth/register", Answers.Registration(Ada));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "mail_unavailable"), await site.Browser().PostAsync("/api/auth/forgot-password", new { email = Ada }).AnswerAsync());
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "mail_unavailable"), await site.Browser().PostAsync("/api/auth/register", Answers.Registration("bob@example.org")).AnswerAsync());
        Assert.Equal(1L, await site.Database.ScalarAsync("select count(*) from users"));
    }

    [PostgresTheory]
    [InlineData("not-an-address", Password, "invalid_email")]
    [InlineData("ada@example", Password, "invalid_email")]
    [InlineData("adä@example.org", Password, "invalid_email")]
    [InlineData(null, Password, "invalid_email")]
    [InlineData(Ada, "short", "password_too_short")]
    [InlineData(Ada, null, "password_too_short")]
    [InlineData(Ada, "aaaaaaaaaaaaaa", "password_too_simple")]
    [InlineData(Ada, Ada, "password_too_simple")]
    public async Task What_cannot_be_right_is_refused_with_a_reason(string? email, string? password, string code)
    {
        await using var site = await AccountSite.StartAsync();

        Assert.Equal((HttpStatusCode.BadRequest, code), await site.Browser().PostAsync("/api/auth/register", new { email, password }).AnswerAsync());
        Assert.Empty(site.Mails.All);
    }
}
