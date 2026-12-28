using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Services;
using CanliSkor.Infrastructure.ApiFootball;

namespace CanliSkor.Api.Workers;

/// <summary>
/// Gives the player ratings their rhythm, apart from the scores: whatever their source does, nothing here can hold up
/// a goal. A round with nothing due looks at the memory only. What is asked, and whether it may be, is decided in
/// <see cref="IMatchRatings"/>. What came goes straight to the pages that have the match open: a rating also changes
/// when nothing else does, and once more after the final whistle, when no other update follows.
/// </summary>
internal sealed partial class MatchRatingsWorker(
    IMatchRatings ratings,
    PlayerRatings playerRatings,
    IMatchStore store,
    IMatchDetailEnricher enricher,
    IMatchUpdatePublisher publisher,
    TimeProvider timeProvider,
    ILogger<MatchRatingsWorker> logger) : BackgroundService
{
    internal static readonly TimeSpan Rhythm = TimeSpan.FromSeconds(15);

    /// <summary>The first scores and the first visitors come first.</summary>
    internal static readonly TimeSpan AfterStart = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(AfterStart, timeProvider, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var (leagueCode, matchId) in await ratings.RefreshAsync(stoppingToken))
                {
                    await PublishAsync(leagueCode, matchId, stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogCrashed(ex);
            }

            await Task.Delay(Rhythm, timeProvider, stoppingToken);
        }
    }

    /// <summary>The same message as for any other news of the match, so a page needs to know only one.</summary>
    private async Task PublishAsync(string leagueCode, string matchId, CancellationToken cancellationToken)
    {
        if (await store.GetDetailAsync(leagueCode, matchId, cancellationToken) is { } snapshot)
        {
            await publisher.PublishDetailAsync(playerRatings.AddTo(snapshot with { Detail = enricher.AddKnown(snapshot.Detail) }), cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error while refreshing the player ratings")]
    private partial void LogCrashed(Exception exception);
}

internal static partial class MatchRatingsWarnings
{
    /// <summary>Switched on but without a key: easily overlooked, as everything else works.</summary>
    public static void WarnIfRatingsLackTheirKey(this WebApplication app)
    {
        if (app.Configuration.GetValue<bool>($"{ApiFootballOptions.SectionName}:{nameof(ApiFootballOptions.Enabled)}")
            && !app.Services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IMatchRatings)))
        {
            LogNoKey(app.Logger, ApiFootballOptions.KeySettingName);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Player ratings are switched on, but {Setting} is missing or can't be a key. There are none; everything else works")]
    private static partial void LogNoKey(ILogger logger, string setting);
}
