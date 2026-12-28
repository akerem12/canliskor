using System.Net;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Accounts;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Polling;
using CanliSkor.Infrastructure.Accounts;
using CanliSkor.Infrastructure.ApiFootball;
using CanliSkor.Infrastructure.Caching;
using CanliSkor.Infrastructure.Email;
using CanliSkor.Infrastructure.Espn;
using CanliSkor.Infrastructure.F1Db;
using CanliSkor.Infrastructure.Formula1Com;
using CanliSkor.Infrastructure.Http;
using CanliSkor.Infrastructure.Jolpica;
using CanliSkor.Infrastructure.Wikipedia;
using CanliSkor.Infrastructure.Portraits;
using CanliSkor.Infrastructure.Push;
using CanliSkor.Infrastructure.Storage;
using CanliSkor.Infrastructure.Transfermarkt;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CanliSkor.Infrastructure;

public static class DependencyInjection
{
    private const long MiB = 1024 * 1024;

    /// <param name="isProduction">Stricter where development needs room, such as a database without TLS on this computer.</param>
    /// <exception cref="FormatException">DATABASE_URL can't be used; the message says why without repeating it.</exception>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration, bool isProduction)
    {
        // Each client would write the address of every request to the log, and add it to whatever else is logged while the
        // request is under way. An address can hold a key (TheSportsDB) or be a secret itself (a push subscription).
        services.ConfigureHttpClientDefaults(client => client.RemoveAllLoggers());

        services.AddOptions<EspnOptions>()
            .Bind(configuration.GetSection(EspnOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var espn = services.AddHttpClient<EspnFootballDataProvider>((sp, client) =>
            {
                client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<EspnOptions>>().Value.BaseUrl);
            })
            // Fourteen leagues at once, all in play, come to about 170 requests a minute, their matches' details on top.
            .AddBudget(perMinute: 400, livePerMinute: 900);
        // Retry with exponential backoff + jitter, per-attempt and total timeouts, circuit breaker. The live scores
        // have a circuit of their own: pages that fail, however many are opened, can't cut them off.
        // Told that it was too much, asking three more times within seconds is the wrong answer: the poller waits instead.
        espn.AddStandardResilienceHandler(options => options.Retry.ShouldHandle = attempt => ValueTask.FromResult(
                attempt.Outcome.Result?.StatusCode != HttpStatusCode.TooManyRequests && HttpClientResiliencePredicates.IsTransient(attempt.Outcome)))
            .SelectPipelineBy(_ => _ => LiveWork.IsCurrent ? "live" : "visitors");
        // A whole year of a league is about 4 MB.
        espn.AllowOnly(new AllowedHosts("site.api.espn.com", EspnRef.CoreHost), maxAnswerBytes: 16 * MiB);

        services.AddSingleton<EspnDayCache>();
        services.AddSingleton<EspnPlayerHistoryCache>();

        services.AddOptions<TransfermarktOptions>().Bind(configuration.GetSection(TransfermarktOptions.SectionName));
        services.AddHttpClient(TransfermarktEnrichmentService.ApiClientName, (sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<TransfermarktOptions>>().Value.ApiBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(6);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        })
            .AddBudget(perMinute: 120)
            .AddHttpMessageHandler(sp => PauseHandler(sp, TransfermarktEnrichmentService.ApiClientName))
            .AllowOnly(new AllowedHosts("tmapi-alpha.transfermarkt.technology"), maxAnswerBytes: 4 * MiB);
        services.AddHttpClient(TransfermarktEnrichmentService.WebClientName, (sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<TransfermarktOptions>>().Value.WebBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(6);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        })
            .AddBudget(perMinute: 60)
            .AddHttpMessageHandler(sp => PauseHandler(sp, TransfermarktEnrichmentService.WebClientName))
            .AllowOnly(new AllowedHosts("www.transfermarkt.com"), maxAnswerBytes: 4 * MiB);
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
        })
            .AddBudget(perMinute: 120)
            .AllowOnly(new AllowedHosts("drop-api.ea.com"), maxAnswerBytes: 4 * MiB);
        services.AddHttpClient(PlayerPortraitService.SportsDbClientName, (sp, client) =>
        {
            var portraits = sp.GetRequiredService<IOptions<PortraitOptions>>().Value;
            client.BaseAddress = new Uri(new Uri(portraits.SportsDbBaseUrl), $"{Uri.EscapeDataString(portraits.SportsDbApiKey)}/");
            client.Timeout = TimeSpan.FromSeconds(4);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        })
            // The free key is good for 30 a minute.
            .AddBudget(perMinute: 25)
            .AllowOnly(new AllowedHosts("www.thesportsdb.com"), maxAnswerBytes: 4 * MiB);
        services.AddHttpClient(PlayerPortraitService.FotMobSearchClientName, (sp, client) =>
        {
            client.BaseAddress = new Uri(sp.GetRequiredService<IOptions<PortraitOptions>>().Value.FotMobSearchBaseUrl);
            client.Timeout = TimeSpan.FromSeconds(4);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        })
            // One a player: about 50 for a match, 30 for a squad.
            .AddBudget(perMinute: 240)
            .AllowOnly(new AllowedHosts("apigw.fotmob.com"), maxAnswerBytes: 4 * MiB);
        services.AddSingleton<PlayerPortraitService>();
        services.AddSingleton<IEnrichmentWarmup, EnrichmentWarmup>();

        services.AddHttpClient(EspnPlayerStatsClient.HttpClientName, client =>
        {
            client.BaseAddress = new Uri($"https://{EspnRef.CoreHost}/v2/sports/soccer/");
            client.Timeout = TimeSpan.FromSeconds(6);
        })
            // One a player who took part: about 30 for a match.
            .AddBudget(perMinute: 400, livePerMinute: 400)
            .AllowOnly(new AllowedHosts(EspnRef.CoreHost), maxAnswerBytes: 4 * MiB);
        services.AddSingleton<EspnPlayerStatsClient>();

        services.AddHttpClient(EspnExpectedGoals.HttpClientName, client =>
        {
            client.BaseAddress = new Uri($"https://{EspnRef.CoreHost}/v2/sports/soccer/");
            client.Timeout = TimeSpan.FromSeconds(6);
        })
            // One a shot, about 25 for a match, twice: during and after it.
            .AddBudget(perMinute: 200)
            .AllowOnly(new AllowedHosts(EspnRef.CoreHost), maxAnswerBytes: MiB);
        services.AddSingleton<IExpectedGoalsSource, EspnExpectedGoals>();

        services.AddHttpClient(EspnPlayerNumbers.HttpClientName, client =>
        {
            client.BaseAddress = new Uri($"https://{EspnRef.CoreHost}/v2/sports/soccer/");
            client.Timeout = TimeSpan.FromSeconds(8);
        })
            // About 14 for a player seen for the first time, 65 for a league's boards per 90 minutes, 22 for each of the others.
            .AddBudget(perMinute: 400)
            .AllowOnly(new AllowedHosts(EspnRef.CoreHost), maxAnswerBytes: 4 * MiB);
        services.AddSingleton<IPlayerNumbersSource, EspnPlayerNumbers>();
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
        // No budget for notifications: none may be lost to a limit of our own. The number of subscribers is bounded.
        services.AddHttpClient<WebPushSender>(client => client.Timeout = TimeSpan.FromSeconds(15))
            .AllowOnly(new AllowedHosts([.. PushSubscriber.PushServiceHosts]), maxAnswerBytes: MiB, maxRedirects: 0);

        // The Android app is reached through Firebase. The access token is kept between sends, hence the singleton.
        services.AddOptions<FirebaseOptions>().Bind(configuration.GetSection(FirebaseOptions.SectionName));
        services.AddHttpClient(FirebaseAccessTokens.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
            .AllowOnly(new AllowedHosts("oauth2.googleapis.com"), maxAnswerBytes: MiB, maxRedirects: 0);
        services.AddSingleton<FirebaseAccessTokens>();
        services.AddHttpClient<FcmPushSender>(client => client.Timeout = TimeSpan.FromSeconds(15))
            .AllowOnly(new AllowedHosts("fcm.googleapis.com"), maxAnswerBytes: MiB, maxRedirects: 0);

        services.AddTransient<IPushSender, ChannelPushSender>();
        services.AddTransient<IPushTokenVerifier>(sp => sp.GetRequiredService<FcmPushSender>());

        // With a database the subscribers outlive a restart; without one everything else works the same.
        var databaseUrl = configuration[DatabaseUrl.SettingName];
        if (string.IsNullOrWhiteSpace(databaseUrl))
        {
            services.AddSingleton<IPushSubscriberStore, NoPushSubscriberStore>();
        }
        else
        {
            // Read right here: an address that can't be used stops the start, instead of showing up on the first write.
            var connectionString = DatabaseUrl.ToConnectionString(databaseUrl, isProduction);
            services.AddOptions<DatabaseOptions>().Bind(configuration.GetSection(DatabaseOptions.SectionName));
            services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
            services.AddSingleton(MigratorFor(configuration[DatabaseUrl.MigrationSettingName], isProduction));
            services.AddSingleton<PostgresPushSubscriberStore>();
            if (services.AddEncryption(configuration))
            {
                services.AddAccountStorage(configuration, isProduction);
            }
        }

        services.AddFormula1(configuration);
        services.AddApiFootball(configuration);

        services.AddMemoryCache(options => options.SizeLimit = InMemoryMatchStore.CacheSizeLimit);
        services.AddSingleton<IMatchStore, InMemoryMatchStore>();

        return services;
    }

    /// <summary>With a key the push addresses are encrypted; without one everything stays as it was.</summary>
    /// <returns>Whether there is a key.</returns>
    /// <exception cref="FormatException">The key is too short.</exception>
    private static bool AddEncryption(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(EncryptionOptions.SectionName).Get<EncryptionOptions>() ?? new EncryptionOptions();
        if (string.IsNullOrWhiteSpace(options.Key))
        {
            services.AddSingleton<IPushSubscriberStore>(sp => sp.GetRequiredService<PostgresPushSubscriberStore>());
            return false;
        }

        // Read right here, like the database's address: a key that can't be used stops the start.
        var encryption = new DataEncryption(options);
        services.AddSingleton(_ => encryption);
        services.AddSingleton<IPushSubscriberStore, EncryptedPushSubscriberStore>();
        return true;
    }

    /// <summary>
    /// Accounts need a place that outlives a restart, so there are none without a database. Nor without the key: only
    /// the encrypted table can say whose a notified device is, and signing out has to be able to silence it.
    /// </summary>
    private static void AddAccountStorage(this IServiceCollection services, IConfiguration configuration, bool isProduction)
    {
        services.AddAccounts();
        services.AddSingleton<IPasswordHasher<Account>, Argon2PasswordHasher>();
        services.AddScoped<IUserStore<Account>, PostgresUserStore>();
        services.AddSingleton<IAccountStore, PostgresAccountStore>();
        services.AddSingleton<IUserDataStore, PostgresUserDataStore>();

        services.AddOptions<EmailOptions>().Bind(configuration.GetSection(EmailOptions.SectionName));
        services.AddHttpClient(HttpEmailSender.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
            .AllowOnly(new AllowedHosts("api.brevo.com", "api.resend.com"), maxAnswerBytes: MiB, maxRedirects: 0);
        var email = configuration.GetSection(EmailOptions.SectionName).Get<EmailOptions>();
        if (email is { IsComplete: true })
        {
            services.AddSingleton<IEmailSender, HttpEmailSender>();
        }
        else if (isProduction)
        {
            services.AddSingleton<IEmailSender, NoEmailSender>();
        }
        else
        {
            services.AddSingleton<IEmailSender, ConsoleEmailSender>();
        }
    }

    private static Func<IServiceProvider, DatabaseMigrator> MigratorFor(string? url, bool isProduction)
    {
        var connectionString = string.IsNullOrWhiteSpace(url) ? null : DatabaseUrl.ToConnectionString(url, isProduction);
        return services => new DatabaseMigrator(
            // Used once at the start, if at all: no connection of it stays open.
            connectionString is null ? services.GetRequiredService<NpgsqlDataSource>() : NpgsqlDataSource.Create($"{connectionString};Pooling=false"),
            services.GetRequiredService<ILogger<DatabaseMigrator>>());
    }

    /// <summary>
    /// Player ratings, only if they are switched on and there is a key. Otherwise nothing of them exists: no client that
    /// could call, no worker, and nobody holding the key.
    /// </summary>
    private static void AddApiFootball(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(ApiFootballOptions.SectionName);
        if (!section.GetValue<bool>(nameof(ApiFootballOptions.Enabled)) || ApiFootballOptions.KeyFrom(configuration) is not { } key)
        {
            return;
        }

        services.AddOptions<ApiFootballOptions>()
            .Bind(section)
            .ValidateDataAnnotations()
            .Validate(
                options => options.Leagues.All(ApiFootballOptions.LeagueIds.ContainsKey),
                $"{ApiFootballOptions.SectionName}:{nameof(ApiFootballOptions.Leagues)} may only name {string.Join(", ", ApiFootballOptions.LeagueIds.Keys)}.")
            .ValidateOnStart();

        services.AddSingleton(sp => new ApiFootballQuota(
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<IOptions<ApiFootballOptions>>().Value.KeepUnused));
        services.AddKeyedSingleton(ApiFootballClient.HttpClientName, (sp, _) => new FailurePause(sp.GetRequiredService<TimeProvider>()));
        services.AddHttpClient(ApiFootballClient.HttpClientName, client =>
        {
            client.BaseAddress = new Uri($"https://{ApiFootballOptions.Host}/");
            client.Timeout = TimeSpan.FromSeconds(12);
            client.DefaultRequestHeaders.Add("x-apisports-key", key);
        })
            // What the plan allows. ApiFootballQuota, which every request asks first, stays below it.
            .AddBudget(perMinute: 10)
            .AddHttpMessageHandler(sp => new FailurePauseHandler(
                sp.GetRequiredKeyedService<FailurePause>(ApiFootballClient.HttpClientName),
                TimeSpan.FromSeconds(10),
                sp.GetRequiredService<ILogger<FailurePauseHandler>>()))
            // No redirect at all: the key would go along to wherever it leads.
            // The list of a busy Saturday, about a kilobyte for each match in the world, is the longest answer.
            .AllowOnly(new AllowedHosts(ApiFootballOptions.Host), maxAnswerBytes: 4 * MiB, maxRedirects: 0);
        services.AddSingleton<ApiFootballClient>();
        services.AddSingleton<IMatchRatings, ApiFootballRatings>();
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
                sp.GetRequiredService<ILogger<FailurePauseHandler>>()))
            .AllowOnly(new AllowedHosts("api.jolpi.ca"), maxAnswerBytes: 8 * MiB);

        services.AddSingleton<IFormula1DataProvider, JolpicaFormula1DataProvider>();
        services.AddSingleton<IFormula1Store, InMemoryFormula1Store>();

        // Careers and pictures are extras of a page, so their clients fail on their own.
        // GitHub hands its release files over from another host of its own.
        services.AddFormula1Client(F1DbCareerProvider.HttpClientName, TimeSpan.FromSeconds(20), perMinute: 10,
            new AllowedHosts("github.com", ".githubusercontent.com"));
        services.AddSingleton<IFormula1CareerProvider, F1DbCareerProvider>();
        services.AddFormula1Client(WikipediaPictureProvider.HttpClientName, TimeSpan.FromSeconds(8), perMinute: 60, new AllowedHosts("en.wikipedia.org"));
        services.AddSingleton<IFormula1PictureProvider, WikipediaPictureProvider>();
        services.AddSingleton<IFormula1OfficialPictures, Formula1ComPictures>();
    }

    private static void AddFormula1Client(this IServiceCollection services, string name, TimeSpan timeout, int perMinute, AllowedHosts hosts)
    {
        services.AddKeyedSingleton(name, (sp, _) => new FailurePause(sp.GetRequiredService<TimeProvider>()));
        services.AddHttpClient(name, (sp, client) =>
        {
            client.Timeout = timeout;
            client.DefaultRequestHeaders.UserAgent.ParseAdd(sp.GetRequiredService<IOptions<JolpicaOptions>>().Value.UserAgent);
        })
            .AddBudget(perMinute)
            .AddHttpMessageHandler(sp => new FailurePauseHandler(
                sp.GetRequiredKeyedService<FailurePause>(name), TimeSpan.FromSeconds(8), sp.GetRequiredService<ILogger<FailurePauseHandler>>()))
            .AllowOnly(hosts, maxAnswerBytes: 50 * MiB);
    }

    /// <summary>Transfermarkt normally answers within half a second. The limit is below what an opening page waits.</summary>
    private static FailurePauseHandler PauseHandler(IServiceProvider services, string clientName) => new(
        services.GetRequiredKeyedService<FailurePause>(clientName),
        TimeSpan.FromSeconds(3),
        services.GetRequiredService<ILogger<FailurePauseHandler>>());
}
