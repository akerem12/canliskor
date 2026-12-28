using System.Net;
using System.Text.Json;
using CanliSkor.Api.Workers;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Options;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace CanliSkor.Api.Tests;

public class HealthEndpointsTests
{
    private static readonly string[] Leagues = ["tur.1", "eng.1"];

    [Fact]
    public async Task Alive_and_ready_are_two_things_and_neither_asks_the_database()
    {
        var database = new UnreachableStore();
        await using var server = Server(database, services =>
        {
            // Nothing that would load anything by itself.
            foreach (var worker in services.Where(service => service.ServiceType == typeof(IHostedService)
                && service.ImplementationType?.Namespace == typeof(ScoreboardPollingWorker).Namespace).ToList())
            {
                services.Remove(worker);
            }
        });
        using var client = server.CreateClient();
        var store = server.Services.GetRequiredService<IMatchStore>();

        Assert.Equal("Healthy", await client.GetStringAsync("/health"));
        await AssertReadiness(client, HttpStatusCode.ServiceUnavailable, "starting", "Loading", missing: 2);

        var today = Core.Time.IstanbulTime.Today(TimeProvider.System);
        foreach (var league in Leagues)
        {
            await store.SetAsync(new ScoreboardSnapshot(new LeagueScoreboard(new League(league, league), today, []), DateTimeOffset.UtcNow));
        }

        await AssertReadiness(client, HttpStatusCode.OK, "ready", "Complete", missing: 0);
        Assert.Equal(0, database.Calls);
    }

    [Fact]
    public async Task What_can_wait_starts_after_the_first_scores()
    {
        var order = new List<string>();
        var bothSeen = new TaskCompletionSource();
        await using var server = Server(new UnreachableStore(), services =>
        {
            services.AddSingleton<IEnrichmentWarmup>(new Warmup(() =>
            {
                lock (order)
                {
                    order.Add("photos");
                }

                bothSeen.TrySetResult();
            }));
            services.AddTransient<IFootballDataProvider>(_ => new StubFootballDataProvider
            {
                Asked = league =>
                {
                    lock (order)
                    {
                        order.Add(league);
                    }
                },
            });
        });
        using var client = server.CreateClient();

        await bothSeen.Task.WaitAsync(TimeSpan.FromSeconds(20));

        // Two leagues, today and yesterday each, then the photos.
        lock (order)
        {
            Assert.Equal("photos", order[4]);
        }
    }

    private static async Task AssertReadiness(HttpClient client, HttpStatusCode code, string status, string scores, int missing)
    {
        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(code, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(status, json.RootElement.GetProperty("status").GetString());
        Assert.Equal(scores, json.RootElement.GetProperty("scores").GetString());
        Assert.Equal(missing, json.RootElement.GetProperty("missingLeagues").GetInt32());
        Assert.False(json.RootElement.GetProperty("notifications").GetBoolean());
    }

    private static WebApplicationFactory<Program> Server(UnreachableStore database, Action<IServiceCollection> configure) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("API_FOOTBALL_KEY", "").ConfigureTestServices(services =>
        {
            services.RemoveAll<IEnrichmentWarmup>();
            services.PostConfigure<FootballOptions>(options =>
            {
                options.Leagues.Clear();
                foreach (var league in Leagues)
                {
                    options.Leagues.Add(league);
                }
            });
            services.AddSingleton<IPushSubscriberStore>(database);
            configure(services);
        }));

    private sealed class UnreachableStore : IPushSubscriberStore
    {
        public int Calls;

        public bool IsPersistent => true;

        public Task<IReadOnlyList<PushSubscriber>?> LoadAllAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult<IReadOnlyList<PushSubscriber>?>(null);
        }

        public Task<bool> SaveAsync(PushSubscriber subscriber, CancellationToken cancellationToken = default) => Failed();

        public Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken = default) => Failed();

        private Task<bool> Failed()
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(false);
        }
    }

    private sealed class Warmup(Action started) : IEnrichmentWarmup
    {
        public Task WarmUpAsync(CancellationToken cancellationToken)
        {
            started();
            return Task.CompletedTask;
        }
    }
}
