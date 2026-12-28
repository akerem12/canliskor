using System.Net;
using System.Text.Json;
using CanliSkor.Core.Notifications;
using CanliSkor.Infrastructure.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace CanliSkor.Api.Tests.Accounts;

/// <summary>A device's notifications belong to whoever is signed in on it, follow the account, and end with the session.</summary>
public class AccountNotificationTests
{
    private const string Ada = "ada@example.org";
    private const string Bob = "bob@example.org";
    private static readonly DateTimeOffset Kickoff = new(2026, 10, 9, 20, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task What_is_chosen_on_one_device_is_notified_on_all_of_the_accounts()
    {
        await using var site = await AccountSite.StartAsync();
        var phone = await site.SignedInAsync(Ada);
        var laptop = site.Browser();
        await laptop.LogInAsync(Ada);
        var (onPhone, onLaptop) = (await LinkedAsync(phone, "phone"), await LinkedAsync(laptop, "laptop"));
        var stranger = await SubscribedAsync(site.Browser(), "stranger", "999");

        await PutAsync(laptop, "favorites/teams/432", new { leagueCode = "tur.1" });
        await PutAsync(phone, "matches/77/preference", new { leagueCode = "tur.1", kickoff = Kickoff, preference = "mute" });
        await PutAsync(phone, "matches/78/preference", new { leagueCode = "tur.1", kickoff = Kickoff, preference = "watch" });
        await phone.SendAsync(HttpMethod.Patch, "/api/me/preferences", new { language = "tr" });

        foreach (var id in new[] { onPhone, onLaptop })
        {
            var subscriber = Find(site, id)!;
            Assert.Equal(["432"], subscriber.TeamIds);
            Assert.Equal(["77"], subscriber.Muted);
            Assert.Equal(["78"], subscriber.MatchIds);
            Assert.Equal("tr", subscriber.Language);
        }

        Assert.Equal(["999"], Find(site, stranger)!.TeamIds);
        Assert.Equal("en", Find(site, stranger)!.Language);

        await laptop.SendAsync(HttpMethod.Delete, "/api/me/favorites/teams/432");
        Assert.Empty(Find(site, onPhone)!.TeamIds);
    }

    /// <summary>The account's tables are what counts, not what a device had when it was linked or says on a visit.</summary>
    [PostgresFact]
    public async Task After_a_restart_and_on_every_visit_it_is_still_the_account_that_decides()
    {
        await using var site = await AccountSite.StartAsync();
        var phone = await site.SignedInAsync(Ada);
        var id = await LinkedAsync(phone, "phone", "111");
        await PutAsync(phone, "favorites/teams/432", new { leagueCode = "tur.1" });

        site.Restart();
        await LoadedAsync(site);
        Assert.Equal(["432"], Find(site, id)!.TeamIds);

        Assert.Equal(HttpStatusCode.OK, (await LinkAsync(phone, id, "phone", "222")).Status);
        Assert.Equal(["432"], Find(site, id)!.TeamIds);
        // Both the session and the subscription are on one device now, under the name found at sign-in.
        var device = Assert.Single((await phone.ReadAsync("/api/me/devices")).EnumerateArray());
        Assert.Equal((id.ToString(), "iPhone · Safari"), (device.GetProperty("id").GetString(), device.GetProperty("name").GetString()));
        Assert.True(device.GetProperty("hasNotifications").GetBoolean() && device.GetProperty("isCurrent").GetBoolean());
    }

    [PostgresFact]
    public async Task Signing_out_silences_this_device_and_no_other()
    {
        await using var site = await AccountSite.StartAsync();
        var phone = await site.SignedInAsync(Ada);
        var laptop = site.Browser();
        await laptop.LogInAsync(Ada);
        var (onPhone, onLaptop) = (await LinkedAsync(phone, "phone"), await LinkedAsync(laptop, "laptop"));

        await phone.PostAsync("/api/auth/logout");

        Assert.Null(Find(site, onPhone));
        Assert.NotNull(Find(site, onLaptop));
        site.Restart();
        await LoadedAsync(site);
        Assert.Equal(onLaptop, Assert.Single(All(site)).Id);
        // The guest who is left starts from nothing: neither the old secret nor the account's teams are any use.
        Assert.Equal(HttpStatusCode.NotFound, (await phone.SendAsync(HttpMethod.Put, $"/api/push/subscriptions/{onPhone}", Subscription("phone")).AnswerAsync()).Status);
    }

    [PostgresTheory]
    [InlineData("session")]
    [InlineData("device")]
    [InlineData("everywhere")]
    [InlineData("password")]
    [InlineData("reset")]
    [InlineData("delete")]
    [InlineData("replaced")]
    public async Task Whatever_ends_a_session_ends_its_notifications(string how)
    {
        await using var site = await AccountSite.StartAsync();
        var phone = await site.SignedInAsync(Ada);
        var laptop = site.Browser();
        await laptop.LogInAsync(Ada);
        var (onPhone, onLaptop) = (await LinkedAsync(phone, "phone"), await LinkedAsync(laptop, "laptop"));
        var bob = await site.SignedInAsync(Bob);
        var onBobs = await LinkedAsync(bob, "bobs");
        var session = (await laptop.ReadAsync("/api/me/sessions")).EnumerateArray().Single(s => !s.GetProperty("isCurrent").GetBoolean());

        var answer = how switch
        {
            "session" => await laptop.SendAsync(HttpMethod.Delete, $"/api/me/sessions/{session.GetProperty("id").GetString()}"),
            "device" => await laptop.SendAsync(HttpMethod.Delete, $"/api/me/devices/{onPhone}"),
            "everywhere" => await laptop.PostAsync("/api/auth/logout-all"),
            "password" => await laptop.PostAsync("/api/auth/change-password", new { currentPassword = AccountSite.Password, newPassword = "another good password" }),
            "reset" => await ResetAsync(site),
            "delete" => await laptop.SendAsync(HttpMethod.Delete, "/api/me", new { password = AccountSite.Password }),
            _ => await phone.LogInAsync(Bob),
        };

        Assert.True(answer.IsSuccessStatusCode);
        // The one it was done from stays where it stays signed in.
        var laptopStays = how is "session" or "device" or "password" or "replaced";
        Assert.Equal((false, laptopStays, true), (Find(site, onPhone) is not null, Find(site, onLaptop) is not null, Find(site, onBobs) is not null));
        site.Restart();
        await LoadedAsync(site);
        Assert.Equal(laptopStays ? 2 : 1, All(site).Count);
        if (how == "password")
        {
            Assert.Equal(HttpStatusCode.OK, (await LinkAsync(laptop, onLaptop, "laptop")).Status);
        }
    }

    [PostgresFact]
    public async Task A_session_that_only_ran_out_leaves_the_notifications_on()
    {
        await using var site = await AccountSite.StartAsync();
        var phone = await site.SignedInAsync(Ada);
        var id = await LinkedAsync(phone, "phone");

        site.Time.Advance(TimeSpan.FromDays(40));

        Assert.False(await phone.IsSignedInAsync());
        Assert.NotNull(Find(site, id));
    }

    [PostgresFact]
    public async Task A_device_is_linked_by_its_secret_and_never_changes_hands()
    {
        await using var site = await AccountSite.StartAsync();
        var (ada, bob) = (await site.SignedInAsync(Ada), await site.SignedInAsync(Bob));
        var id = await SubscribedAsync(ada, "phone", "111");
        var secret = ada.Headers["X-Push-Secret"];

        // Knowing the id and the address is not enough, nor is a session alone.
        bob.Headers["X-Push-Secret"] = new string('x', 43);
        Assert.Equal(HttpStatusCode.NotFound, (await LinkAsync(bob, id, "phone")).Status);
        Assert.Equal((HttpStatusCode.Unauthorized, "signed_out"), await LinkAsync(site.Browser(), id, "phone"));
        Assert.Null(Find(site, id)!.AccountId);

        Assert.Equal(HttpStatusCode.OK, (await LinkAsync(ada, id, "phone")).Status);

        // The same browser, now with Bob signed in: Ada's subscription isn't his, whatever secret he has. He makes one.
        bob.Headers["X-Push-Secret"] = secret;
        Assert.Equal(HttpStatusCode.NotFound, (await LinkAsync(bob, id, "phone")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.SendAsync(HttpMethod.Put, $"/api/push/subscriptions/{id}", Subscription("phone", "5")).AnswerAsync()).Status);
        var bobs = await LinkedAsync(bob, "phone");

        Assert.NotEqual(id, bobs);
        // One address, one owner: Ada is no longer notified in a browser that Bob uses.
        Assert.Equal(bobs, Assert.Single(All(site)).Id);
        Assert.Equal(1L, await site.Database.ScalarAsync("select count(*) from push_subscriptions"));
        Assert.Equal(1L, await site.Database.ScalarAsync($"select count(*) from devices d join users u on u.id = d.user_id where u.email = '{Bob}'"));
    }

    [PostgresFact]
    public async Task Linking_while_the_database_is_away_changes_nothing()
    {
        await using var site = await AccountSite.StartAsync();
        var phone = await site.SignedInAsync(Ada);
        var id = await SubscribedAsync(phone, "phone", "111");

        await site.Database.SetReachableAsync(false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await LinkAsync(phone, id, "phone")).Status);
        Assert.Equal(["111"], Find(site, id)!.TeamIds);

        await site.Database.SetReachableAsync(true);
        Assert.Equal(HttpStatusCode.OK, (await LinkAsync(phone, id, "phone")).Status);
        Assert.Empty(Find(site, id)!.TeamIds);
    }

    private static async Task<HttpResponseMessage> ResetAsync(AccountSite site)
    {
        site.Time.Advance(TimeSpan.FromMinutes(2));
        await site.Browser().PostAsync("/api/auth/forgot-password", new { email = Ada });
        return await site.Browser().PostAsync(
            "/api/auth/reset-password", new { token = await site.Mails.LinkForAsync(Ada, 2), password = "another good password" });
    }

    internal static async Task<Guid> LinkedAsync(Browser browser, string name, params string[] teamIds)
    {
        var id = await SubscribedAsync(browser, name, teamIds);
        Assert.Equal(HttpStatusCode.OK, (await LinkAsync(browser, id, name, teamIds)).Status);
        return id;
    }

    /// <summary>As a visitor; from then on the browser shows the subscription's secret.</summary>
    private static async Task<Guid> SubscribedAsync(Browser browser, string name, params string[] teamIds)
    {
        using var response = await browser.PostAsync("/api/push/subscriptions", Subscription(name, teamIds));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var made = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
        browser.Headers["X-Push-Secret"] = made.GetProperty("secret").GetString()!;
        return made.GetProperty("id").GetGuid();
    }

    private static Task<(HttpStatusCode Status, string? Code)> LinkAsync(Browser browser, Guid id, string name, params string[] teamIds) =>
        browser.SendAsync(HttpMethod.Put, $"/api/me/push/{id}", Subscription(name, teamIds)).AnswerAsync();

    private static object Subscription(string name, params string[] teamIds) => new
    {
        endpoint = $"https://web.push.apple.com/{name}",
        keys = new
        {
            p256dh = Convert.ToBase64String([0x04, .. Enumerable.Range(1, 64).Select(i => (byte)i)]),
            auth = Convert.ToBase64String([.. Enumerable.Range(1, 16).Select(i => (byte)i)]),
        },
        language = "en",
        teamIds,
        kickoffReminder = true,
        lineupAlerts = true,
    };

    private static async Task PutAsync(Browser browser, string path, object body) =>
        Assert.Equal(HttpStatusCode.NoContent, (await browser.SendAsync(HttpMethod.Put, $"/api/me/{path}", body).AnswerAsync()).Status);

    private static IReadOnlyList<PushSubscriber> All(AccountSite site) => site.Server.Services.GetRequiredService<PushSubscriberRegistry>().All();

    private static PushSubscriber? Find(AccountSite site, Guid id) => All(site).SingleOrDefault(subscriber => subscriber.Id == id);

    private static async Task LoadedAsync(AccountSite site) =>
        Assert.True(await site.Server.Services.GetRequiredService<PushSubscriberRegistry>().WaitUntilLoadedAsync(TimeSpan.FromSeconds(10)));
}
