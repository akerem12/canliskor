using CanliSkor.Core.Accounts;
using CanliSkor.Core.Notifications;
using Microsoft.Extensions.Options;

namespace CanliSkor.Api.Workers;

/// <summary>
/// Deletes what is past its time: once after each start and then daily. A free server sleeps through any fixed hour,
/// so nothing depends on one; whatever was missed goes at the next start. It works in small portions, each complete
/// in itself, so being stopped halfway does no harm.
/// </summary>
internal sealed partial class CleanUpWorker(
    PushSubscriberRegistry subscribers,
    IServiceProvider services,
    IOptionsMonitor<AccountOptions> options,
    TimeProvider timeProvider,
    ILogger<CleanUpWorker> logger) : BackgroundService
{
    /// <summary>The first visitors after a start come first.</summary>
    private static readonly TimeSpan AfterStart = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Daily = TimeSpan.FromHours(24);
    private static readonly TimeSpan AfterFailure = TimeSpan.FromHours(1);

    private const int Batch = 500;
    private const int MostRounds = 40;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(AfterStart, timeProvider, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = Daily;
            try
            {
                await CleanUpAsync(stoppingToken);
            }
            catch (AccountStorageException ex)
            {
                LogFailed(ex.Message);
                pause = AfterFailure;
            }

            await Task.Delay(pause, timeProvider, stoppingToken);
        }
    }

    internal async Task CleanUpAsync(CancellationToken cancellationToken)
    {
        var (now, keep) = (timeProvider.GetUtcNow(), options.CurrentValue);
        var silent = await subscribers.ForgetUnseenAsync(now - keep.KeepSilentDevices, cancellationToken);

        var rows = 0;
        if (services.GetService<IAccountStore>() is { } store)
        {
            var limits = new CleanUpLimits(now, now - keep.KeepEnded, now - keep.KeepUnverified, now - keep.KeepMatches);
            for (var round = 0; round < MostRounds; round++)
            {
                var gone = await store.CleanUpAsync(limits, Batch, cancellationToken);
                rows += gone;
                if (gone == 0)
                {
                    break;
                }
            }
        }

        if (silent + rows > 0)
        {
            LogDone(rows, silent);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Cleaned up {Rows} rows past their time and {Silent} subscriptions not seen for long")]
    private partial void LogDone(int rows, int silent);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The clean-up will be tried again in an hour: {Problem}")]
    private partial void LogFailed(string problem);
}
