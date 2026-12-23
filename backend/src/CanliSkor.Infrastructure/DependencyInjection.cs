using CanliSkor.Core.Abstractions;
using CanliSkor.Infrastructure.Caching;
using CanliSkor.Infrastructure.Espn;
using CanliSkor.Infrastructure.F1Db;
using CanliSkor.Infrastructure.Formula1Com;
using CanliSkor.Infrastructure.Jolpica;
using CanliSkor.Infrastructure.Wikipedia;
using CanliSkor.Infrastructure.Portraits;
using CanliSkor.Infrastructure.Push;
using CanliSkor.Infrastructure.Storage;
using CanliSkor.Infrastructure.Transfermarkt;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CanliSkor.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<EspnOptions>()
            .Bind(configuration.GetSection(EspnOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddHttpClient<EspnFootballDataProvider>((sp, client) =>
            {
                client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<EspnOptions>>().Value.BaseUrl);
            })
            // Retry with exponential backoff + jitter, per-attempt and total timeouts, circuit breaker.
            .AddStandardResilienceHandler();

        services.AddOptions<TransfermarktOptions>().Bind(configuration.GetSection(TransfermarktOptions.SectionName));
        services.AddHttpClient(TransfermarktEnrichmentService.ApiClientName, (sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<TransfermarktOptions>>().Value.ApiBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(6);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        })
            .AddHttpMessageHandler(sp => PauseHandler(sp, TransfermarktEnrichmentService.ApiClientName));
        services.AddHttpClient(TransfermarktEnrichmentService.WebClientName, (sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<TransfermarktOptions>>().Value.WebBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(6);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        })
            .AddHttpMessageHandler(sp => PauseHandler(sp, TransfermarktEnrichmentService.WebClientName));
        services.AddKeyedSingleton(TransfermarktEnrichmentService.ApiClientName, (sp, _) => new FailurePause(sp.GetRequiredService<TimeProvider>()));
        services.AddKeyedSingleton(TransfermarktEnrichmentService.WebClientName, (sp, _) => new FailurePause(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<TransfermarktEnrichmentService>();

        services.AddOptions<PortraitOptions>().Bind(configuration.GetSection(PortraitOptions.SectionName));
        services.AddHttpClient(PlayerPortraitService.EaClientName, (sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<PortraitOptions>>().Value.EaBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        });
        services.AddHttpClient(PlayerPortraitService.SportsDbClientName, (sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<PortraitOptions>>().Value.SportsDbBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(4);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        });
        services.AddHttpClient(PlayerPortraitService.FotMobSearchClientName, (sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<PortraitOptions>>().Value.FotMobSearchBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(4);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        });
        services.AddSingleton<PlayerPortraitService>();
        services.AddSingleton<IEnrichmentWarmup, EnrichmentWarmup>();

        services.AddHttpClient(EspnPlayerStatsClient.HttpClientName, client =>
        {
            client.BaseAddress = new Uri("https://sports.core.api.espn.com/v2/sports/soccer/");
            client.Timeout = TimeSpan.FromSeconds(6);
        });
        services.AddSingleton<EspnPlayerStatsClient>();
        services.AddSingleton<IMatchExtrasLoader, MatchExtrasLoader>();
        services.AddSingleton<IMatchDetailEnricher, MatchDetailEnricher>();

        services.AddTransient<IFootballDataProvider, HybridFootballDataProvider>();

        services.AddOptions<PushOptions>()
            .Bind(configuration.GetSection(PushOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Singletons: the keys must stay the same for as long as the process lives.
        services.AddSingleton(sp => VapidKeys.FromSecret(sp.GetRequiredService<IOptions<PushOptions>>().Value.Secret));
        services.AddSingleton(sp =>
        {
            var keys = sp.GetRequiredService<VapidKeys>();
            return new VapidAuthentication(keys.PublicKey, keys.PrivateKey) { Subject = sp.GetRequiredService<IOptions<PushOptions>>().Value.Subject };
        });
        services.AddHttpClient<WebPushSender>(client => client.Timeout = TimeSpan.FromSeconds(15));

        // The Android app is reached through Firebase. The access token is kept between sends, hence the singleton.
        services.AddOptions<FirebaseOptions>().Bind(configuration.GetSection(FirebaseOptions.SectionName));
        services.AddHttpClient(FirebaseAccessTokens.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<FirebaseAccessTokens>();
        services.AddHttpClient<FcmPushSender>(client => client.Timeout = TimeSpan.FromSeconds(15));

        services.AddTransient<IPushSender, ChannelPushSender>();

        // With a database the subscribers outlive a restart; without one everything else works the same.
        var databaseUrl = configuration[DatabaseUrl.SettingName];
        if (string.IsNullOrWhiteSpace(databaseUrl))
        {
            services.AddSingleton<IPushSubscriberStore, NoPushSubscriberStore>();
        }
        else
        {
            services.AddSingleton(_ => NpgsqlDataSource.Create(DatabaseUrl.ToConnectionString(databaseUrl)));
            services.AddSingleton<IPushSubscriberStore, PostgresPushSubscriberStore>();
        }

        services.AddFormula1(configuration);

        services.AddMemoryCache(options => options.SizeLimit = InMemoryMatchStore.CacheSizeLimit);
        services.AddSingleton<IMatchStore, InMemoryMatchStore>();

        return services;
    }

    /// <summary>
    /// Formula 1 has a client, a pace, a pause and a cache of its own: whatever happens to its source, football carries on.
    /// </summary>
    private static void AddFormula1(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JolpicaOptions>()
            .Bind(configuration.GetSection(JolpicaOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(sp => new RequestPace(
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<IOptions<JolpicaOptions>>().Value.MaxRequestsPerHour));
        services.AddKeyedSingleton(JolpicaFormula1DataProvider.HttpClientName, (sp, _) => new FailurePause(sp.GetRequiredService<TimeProvider>()));
        services.AddHttpClient(JolpicaFormula1DataProvider.HttpClientName, (sp, client) =>
        {
            var options = sp.GetRequiredService<IOptions<JolpicaOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl);
            // Waiting for a turn and a second try included; below the 30 seconds a page waits.
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
        })
            // The pace comes first, so holding back a request of our own doesn't count as a failure of the site.
            .AddHttpMessageHandler(sp => new RequestPaceHandler(sp.GetRequiredService<RequestPace>(), sp.GetRequiredService<TimeProvider>()))
            .AddHttpMessageHandler(sp => new FailurePauseHandler(
                sp.GetRequiredKeyedService<FailurePause>(JolpicaFormula1DataProvider.HttpClientName),
                TimeSpan.FromSeconds(8),
                sp.GetRequiredService<ILogger<FailurePauseHandler>>()));

        services.AddSingleton<IFormula1DataProvider, JolpicaFormula1DataProvider>();
        services.AddSingleton<IFormula1Store, InMemoryFormula1Store>();

        // Careers and pictures are extras of a page, so their clients fail on their own.
        services.AddFormula1Client(F1DbCareerProvider.HttpClientName, TimeSpan.FromSeconds(20));
        services.AddSingleton<IFormula1CareerProvider, F1DbCareerProvider>();
        services.AddFormula1Client(WikipediaPictureProvider.HttpClientName, TimeSpan.FromSeconds(8));
        services.AddSingleton<IFormula1PictureProvider, WikipediaPictureProvider>();
        services.AddSingleton<IFormula1OfficialPictures, Formula1ComPictures>();
    }

    private static void AddFormula1Client(this IServiceCollection services, string name, TimeSpan timeout)
    {
        services.AddKeyedSingleton(name, (sp, _) => new FailurePause(sp.GetRequiredService<TimeProvider>()));
        services.AddHttpClient(name, (sp, client) =>
        {
            client.Timeout = timeout;
            client.MaxResponseContentBufferSize = 50 * 1024 * 1024;
            client.DefaultRequestHeaders.UserAgent.ParseAdd(sp.GetRequiredService<IOptions<JolpicaOptions>>().Value.UserAgent);
        })
            .AddHttpMessageHandler(sp => new FailurePauseHandler(
                sp.GetRequiredKeyedService<FailurePause>(name), TimeSpan.FromSeconds(8), sp.GetRequiredService<ILogger<FailurePauseHandler>>()));
    }

    /// <summary>Transfermarkt normally answers within half a second. The limit is below what an opening page waits.</summary>
    private static FailurePauseHandler PauseHandler(IServiceProvider services, string clientName) => new(
        services.GetRequiredKeyedService<FailurePause>(clientName),
        TimeSpan.FromSeconds(3),
        services.GetRequiredService<ILogger<FailurePauseHandler>>());
}
