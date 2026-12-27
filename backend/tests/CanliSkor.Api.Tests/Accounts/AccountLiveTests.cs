using System.Net;
using CanliSkor.Api.Hubs;
using CanliSkor.Infrastructure.Tests.Storage;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

namespace CanliSkor.Api.Tests.Accounts;

/// <summary>Pages that are open hear when their account changes elsewhere, and only as long as they are signed in to it.</summary>
public class AccountLiveTests
{
    private const string Ada = "ada@example.org";
    private const string Bob = "bob@example.org";

    [PostgresFact]
    public async Task The_accounts_other_pages_hear_of_a_change_and_nobody_else_does()
    {
        await using var site = await AccountSite.StartAsync();
        var (phone, laptop, bob) = (await site.SignedInAsync(Ada), site.Browser(), await site.SignedInAsync(Bob));
        await laptop.LogInAsync(Ada);
        await using var onPhone = await Page.OpenAsync(site);
        await using var onLaptop = await Page.OpenAsync(site);
        await using var onBobs = await Page.OpenAsync(site);
        await using var guests = await Page.OpenAsync(site);
        Assert.Equal(HttpStatusCode.NoContent, await onPhone.FollowAsync(phone));
        Assert.Equal(HttpStatusCode.NoContent, await onLaptop.FollowAsync(laptop));
        Assert.Equal(HttpStatusCode.NoContent, await onBobs.FollowAsync(bob));

        phone.Headers["X-Live-Connection"] = onPhone.Id;
        await phone.SendAsync(HttpMethod.Put, "/api/me/favorites/leagues/tur.1");
        // Refused, so nothing changed.
        await phone.SendAsync(HttpMethod.Put, "/api/me/favorites/leagues/nope");

        await onLaptop.HeardAsync(1);
        await Task.Delay(100);
        Assert.Equal((0, 1, 0, 0), (onPhone.Count, onLaptop.Count, onBobs.Count, guests.Count));
    }

    [PostgresFact]
    public async Task A_page_that_is_signed_out_hears_that_and_nothing_after_it()
    {
        await using var site = await AccountSite.StartAsync();
        var (phone, laptop) = (await site.SignedInAsync(Ada), site.Browser());
        await laptop.LogInAsync(Ada);
        await using var onPhone = await Page.OpenAsync(site);
        await using var onLaptop = await Page.OpenAsync(site);
        await onPhone.FollowAsync(phone);
        await onLaptop.FollowAsync(laptop);
        var session = (await laptop.ReadAsync("/api/me/sessions")).EnumerateArray().Single(s => !s.GetProperty("isCurrent").GetBoolean());

        await laptop.SendAsync(HttpMethod.Delete, $"/api/me/sessions/{session.GetProperty("id").GetString()}");
        await onPhone.HeardAsync(1);
        Assert.Equal(HttpStatusCode.Unauthorized, await onPhone.FollowAsync(phone));

        await laptop.SendAsync(HttpMethod.Put, "/api/me/favorites/leagues/tur.1");
        await onLaptop.HeardAsync(1);
        await Task.Delay(100);
        Assert.Equal(1, onPhone.Count);

        // A new password: signed in on the page it was changed on, which goes on hearing.
        await laptop.PostAsync("/api/auth/change-password", new { currentPassword = AccountSite.Password, newPassword = "another good password" });
        await laptop.SendAsync(HttpMethod.Put, "/api/me/favorites/leagues/eng.1");
        await onLaptop.HeardAsync(2);
    }

    [PostgresFact]
    public async Task Only_a_connection_that_is_there_can_be_followed_with()
    {
        await using var site = await AccountSite.StartAsync();
        var phone = await site.SignedInAsync(Ada);
        var page = await Page.OpenAsync(site);
        await page.DisposeAsync();

        foreach (var id in new[] { page.Id, "", null })
        {
            Assert.Equal((HttpStatusCode.NotFound, "unknown_connection"), await phone.PostAsync("/api/me/live", new { connectionId = id }).AnswerAsync());
        }

        await using var open = await Page.OpenAsync(site);
        phone.CsrfToken = null;
        Assert.Equal(HttpStatusCode.Forbidden, await open.FollowAsync(phone));
    }

    private sealed class Page(HubConnection connection) : IAsyncDisposable
    {
        private int _count;

        public string Id { get; } = connection.ConnectionId!;

        public int Count => Volatile.Read(ref _count);

        public static async Task<Page> OpenAsync(AccountSite site)
        {
            var connection = new HubConnectionBuilder()
                .WithUrl(new Uri(site.Server.Server.BaseAddress, LiveScoresHub.Path), o =>
                {
                    o.Transports = HttpTransportType.LongPolling;
                    o.HttpMessageHandlerFactory = _ => site.Server.Server.CreateHandler();
                })
                .Build();
            await connection.StartAsync();
            var page = new Page(connection);
            connection.On(nameof(ILiveScoresClient.AccountChanged), () => Interlocked.Increment(ref page._count));
            return page;
        }

        public async Task<HttpStatusCode> FollowAsync(Browser browser) =>
            (await browser.PostAsync("/api/me/live", new { connectionId = Id }).AnswerAsync()).Status;

        public async Task HeardAsync(int count)
        {
            for (var attempt = 0; attempt < 500 && Count < count; attempt++)
            {
                await Task.Delay(10);
            }

            Assert.Equal(count, Count);
        }

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
