using System.Net;
using System.Net.Http.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Notifications;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CanliSkor.Api.Tests;

/// <summary>What the browser is told while the database is away: never that something was stored that wasn't.</summary>
public sealed class PushStorageTests : IDisposable
{
    private const string Subscriptions = "/api/push/subscriptions";

    private readonly SwitchableStore _store = new();
    private readonly Factory _factory;
    private readonly HttpClient _client;
    private readonly PushSubscriberRegistry _registry;

    public PushStorageTests()
    {
        _factory = new Factory(_store);
        _client = _factory.CreateClient();
        _registry = _factory.Services.GetRequiredService<PushSubscriberRegistry>();
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task What_cannot_be_written_is_answered_as_pending_and_written_later()
    {
        Assert.True(await _registry.WaitUntilLoadedAsync(TimeSpan.FromSeconds(5)));
        _store.IsDown = true;

        using var made = await _client.PostAsJsonAsync(Subscriptions, Browser());
        var subscription = (await made.Content.ReadFromJsonAsync<Made>())!;
        using var changed = await SendAsync(HttpMethod.Put, subscription, Browser());

        Assert.Equal((HttpStatusCode.Accepted, "pending"), (made.StatusCode, subscription.Storage));
        Assert.Equal(HttpStatusCode.Accepted, changed.StatusCode);
        Assert.Single(_registry.All());

        _store.IsDown = false;
        Assert.True(await _registry.FlushPendingAsync());
        using var repeated = await SendAsync(HttpMethod.Put, subscription, Browser());

        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(subscription.Id, Assert.Single(_store.Rows).Key);

        _store.IsDown = true;
        using var removed = await SendAsync(HttpMethod.Delete, subscription);
        Assert.Equal(HttpStatusCode.Accepted, removed.StatusCode);
        Assert.Empty(_registry.All());
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, Made made, object? body = null)
    {
        var request = new HttpRequestMessage(method, $"{Subscriptions}/{made.Id}") { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("X-Push-Secret", made.Secret);
        return _client.SendAsync(request);
    }

    private static object Browser() => new
    {
        endpoint = "https://web.push.apple.com/abc",
        keys = new
        {
            p256dh = Convert.ToBase64String([0x04, .. Enumerable.Range(1, 64).Select(i => (byte)i)]),
            auth = Convert.ToBase64String([.. Enumerable.Range(1, 16).Select(i => (byte)i)]),
        },
        kickoffReminder = true,
        lineupAlerts = true,
    };

    private sealed record Made(Guid Id, string Secret, string Storage);

    private sealed class Factory(IPushSubscriberStore store) : MatchEndpointsTests.Factory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton(store));
        }
    }

    private sealed class SwitchableStore : IPushSubscriberStore
    {
        public Dictionary<Guid, PushSubscriber> Rows { get; } = [];

        public bool IsDown { get; set; }

        public bool IsPersistent => true;

        public Task<IReadOnlyList<PushSubscriber>?> LoadAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PushSubscriber>?>(IsDown ? null : [.. Rows.Values]);

        public Task<bool> SaveAsync(PushSubscriber subscriber, CancellationToken cancellationToken = default)
        {
            if (!IsDown)
            {
                Rows[subscriber.Id] = subscriber;
            }

            return Task.FromResult(!IsDown);
        }

        public Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken = default)
        {
            if (!IsDown)
            {
                Rows.Remove(id);
            }

            return Task.FromResult(!IsDown);
        }
    }
}
