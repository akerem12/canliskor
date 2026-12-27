using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CanliSkor.Core.Notifications;
using CanliSkor.Infrastructure.Tests.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace CanliSkor.Api.Tests.Accounts;

/// <summary>Accounts are an extra. Whatever happens to them, the scores go on.</summary>
public class AvailabilityTests
{
    private const string Ada = "ada@example.org";

    [Fact]
    public async Task A_server_without_a_database_has_no_accounts_and_says_so()
    {
        await using var server = new MatchEndpointsTests.Factory();
        using var client = server.CreateClient();

        var session = await client.GetFromJsonAsync<JsonElement>("/api/auth/session");

        Assert.False(session.GetProperty("accounts").GetBoolean());
        Assert.Equal(JsonValueKind.Null, session.GetProperty("user").ValueKind);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "no_accounts"), await client.PostAsJsonAsync("/api/auth/login", new { email = Ada }).AnswerAsync());
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "no_accounts"), await client.GetAsync("/api/me").AnswerAsync());
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "no_accounts"), await client.GetAsync("/api/me/favorites").AnswerAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/leagues").AnswerAsync()).Status);
    }

    /// <summary>"Signed out" would make the page throw away what it knows; "wrong password" would be a lie.</summary>
    [PostgresFact]
    public async Task While_the_database_is_away_nobody_is_signed_out_and_the_scores_go_on()
    {
        await using var site = await AccountSite.StartAsync();
        var browser = await site.SignedInAsync(Ada);
        var session = browser.Session;
        await site.Database.SetReachableAsync(false);

        foreach (var sending in new[] { browser.GetAsync("/api/auth/session"), browser.GetAsync("/api/me/bootstrap"), browser.PostAsync("/api/auth/logout") })
        {
            Assert.Equal((HttpStatusCode.ServiceUnavailable, "unavailable"), await sending.AnswerAsync());
        }

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "unavailable"), await site.Browser().LogInAsync(Ada).AnswerAsync());
        Assert.Equal(session, browser.Session);
        // A visitor doesn't even notice, and no request about scores asks who somebody is.
        Assert.False(await site.Browser().IsSignedInAsync());
        foreach (var path in new[] { "/api/leagues", "/api/leagues/tur.1/standings", "/api/matches/77?league=tur.1", "/api/teams/tur.1/432", "/health" })
        {
            Assert.NotEqual(HttpStatusCode.ServiceUnavailable, (await browser.GetAsync(path).AnswerAsync()).Status);
        }

        await site.Database.SetReachableAsync(true);
        Assert.True(await browser.IsSignedInAsync());
        Assert.DoesNotContain("127.0.0.1", site.Log.All, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Without_a_mail_service_nobody_new_can_come_but_the_others_can_sign_in()
    {
        await using var site = await AccountSite.StartAsync();
        await site.SignedInAsync(Ada);
        site.Mails.IsConfigured = false;

        Assert.False((await site.Browser().ReadAsync("/api/auth/session")).GetProperty("registration").GetBoolean());
        foreach (var path in new[] { "register", "forgot-password", "resend-verification" })
        {
            Assert.Equal((HttpStatusCode.ServiceUnavailable, "mail_unavailable"),
                await site.Browser().PostAsync($"/api/auth/{path}", new { email = Ada, password = AccountSite.Password }).AnswerAsync());
        }

        Assert.Equal(HttpStatusCode.OK, (await site.Browser().LogInAsync(Ada).AnswerAsync()).Status);
    }

    [PostgresFact]
    public async Task The_clean_up_runs_after_every_start_and_catches_up()
    {
        await using var site = await AccountSite.StartAsync();
        await site.SignedInAsync(Ada);
        await site.Browser().PostAsync("/api/auth/register", Answers.Registration("never.confirmed@example.org"));
        Assert.Equal(2L, await site.Database.ScalarAsync("select count(*) from users"));

        // The server sleeps for a month and wakes up.
        site.Time.Advance(TimeSpan.FromDays(31));
        site.Restart();
        _ = site.Server.Services;
        await EventuallyAsync(async () =>
        {
            site.Time.Advance(TimeSpan.FromMinutes(3));
            return await site.Database.ScalarAsync(
                "select (select count(*) from users) * 100 + (select count(*) from user_sessions) * 10 + (select count(*) from auth_tokens)") is 100L;
        });
    }

    [PostgresFact]
    public async Task A_phone_not_seen_for_a_year_is_forgotten()
    {
        await using var site = await AccountSite.StartAsync(("Encryption:Key", new string('k', 40)));
        var registry = site.Server.Services.GetRequiredService<PushSubscriberRegistry>();
        await registry.LoadAsync();
        await registry.RegisterAsync(Phone("https://push.example/old"));
        site.Time.Advance(TimeSpan.FromDays(300));
        await registry.RegisterAsync(Phone("https://push.example/new"));

        site.Time.Advance(TimeSpan.FromDays(66));
        await EventuallyAsync(async () =>
        {
            // The clean-up from the first step may still be at it; then the next is a day from now.
            site.Time.Advance(TimeSpan.FromHours(3));
            return await site.Database.ScalarAsync("select count(*) from push_subscriptions") is 1L;
        });

        Assert.Equal("https://push.example/new", Assert.Single(registry.All()).Endpoint);

        static PushSubscriber Phone(string endpoint) => new(endpoint, "p", "a", "en", new HashSet<string>(["432"]), new HashSet<string>(), KickoffReminder: true, LineupAlerts: false);
    }

    private static async Task EventuallyAsync(Func<Task<bool>> isSo)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (await isSo())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail("It didn't happen.");
    }
}
