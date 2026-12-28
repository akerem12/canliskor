using CanliSkor.Core.Notifications;
using CanliSkor.Core.Services;

namespace CanliSkor.Api.Workers;

/// <summary>
/// Thin hosting loop for <see cref="PlayerRatingNotifier"/>, apart from the other notifications: whatever a rating takes,
/// no goal waits for it. A round with nobody who waits for a rating looks at the memory only. With ratings switched off
/// there is no loop at all.
/// </summary>
internal sealed partial class PlayerRatingNotificationWorker(
    IServiceScopeFactory scopeFactory,
    PlayerRatings ratings,
    TimeProvider timeProvider,
    ILogger<PlayerRatingNotificationWorker> logger) : BackgroundService
{
    internal static readonly TimeSpan Rhythm = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (ratings.AreOn && !stoppingToken.IsCancellationRequested)
        {
            // First the wait: scores and subscribers come first after a start.
            await Task.Delay(Rhythm, timeProvider, stoppingToken);
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PlayerRatingNotifier>().RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                LogRoundCrashed(ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error while sending player ratings")]
    private partial void LogRoundCrashed(Exception exception);
}
