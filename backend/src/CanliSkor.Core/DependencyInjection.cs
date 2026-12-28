using CanliSkor.Core.Accounts;
using CanliSkor.Core.Notifications;
using CanliSkor.Core.Options;
using CanliSkor.Core.Polling;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CanliSkor.Core;

public static class DependencyInjection
{
    public static IServiceCollection AddCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<FootballOptions>()
            .Bind(configuration.GetSection(FootballOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<PollingOptions>()
            .Bind(configuration.GetSection(PollingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<PlayerRatingOptions>().Bind(configuration.GetSection(PlayerRatingOptions.SectionName));

        services.TryAddSingleton(TimeProvider.System);

        // Scoped, not singleton: it depends on IFootballDataProvider, which is a typed HttpClient.
        // Typed clients are short-lived by design; capturing one in a singleton would defeat
        // IHttpClientFactory's handler rotation (e.g. DNS changes would never be picked up).
        services.AddScoped<ScoreboardPoller>();
        services.AddScoped<MatchQueryService>();
        services.AddScoped<OnDemandScoreboardLoader>();
        services.AddScoped<MatchDetailService>();
        services.AddScoped<SquadService>();
        services.AddScoped<LeagueInfoService>();
        services.AddScoped<MatchAnalysisService>();
        services.AddScoped<PlayerStatsService>();
        services.AddScoped<MatchFeedService>();
        services.AddScoped<ExpectedLineupService>();
        services.AddSingleton<OnDemandFetchGate>();
        services.AddSingleton<ProviderMisses>();
        services.AddSingleton<Formula1Service>();
        services.AddSingleton<PlayerRatings>();
        services.AddSingleton<MatchViewerRegistry>();
        services.AddSingleton<PollSchedule>();
        services.AddSingleton<ObservedTimelines>();
        services.AddSingleton<MatchTimelines>();
        services.AddSingleton<MatchCompletion>();
        services.AddScoped<LiveDetailRefresher>();
        services.AddSingleton<PushSubscriberRegistry>();
        services.AddSingleton<NotificationLog>();
        services.AddSingleton<NotificationSignal>();
        services.AddScoped<MatchNotifier>();
        services.AddSingleton<AwaitedRatings>();
        services.AddSingleton<RatingWatch>();
        services.AddScoped<PlayerRatingNotifier>();
        services.AddAccountOptions(configuration);

        return services;
    }
}
