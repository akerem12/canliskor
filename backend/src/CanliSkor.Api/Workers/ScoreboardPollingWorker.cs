using System.Diagnostics;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Options;
using CanliSkor.Core.Polling;
using Microsoft.Extensions.Options;

namespace CanliSkor.Api.Workers;

/// <summary>
/// Thin hosting loop: run a poll, wait as long as the poller says, repeat.
/// All decisions live in <see cref="ScoreboardPoller"/>, which is unit-tested on its own.
/// <para>
/// The preparations for photos and club pages wait until the first round is over. On a free server that has just woken
/// up they would otherwise compete with the one thing its visitor is waiting for.
/// </para>
/// </summary>
internal sealed partial class ScoreboardPollingWorker(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<PollingOptions> pollingOptions,
    TimeProvider timeProvider,
    ILogger<ScoreboardPollingWorker> logger,
    IEnrichmentWarmup? warmup = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var warmingUp = Task.CompletedTask;
        var isFirst = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                // New scope per round: gives the poller a fresh typed HttpClient each time (see AddCore).
                await using var scope = scopeFactory.CreateAsyncScope();
                using var live = LiveWork.Begin();
                delay = await scope.ServiceProvider.GetRequiredService<ScoreboardPoller>().PollAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                // An unhandled exception would stop the BackgroundService (and by default the host).
                // A bug in one round must not end live updates for good, so log and try again later.
                LogPollCrashed(ex);
                delay = pollingOptions.CurrentValue.ErrorRetryInterval;
            }

            if (isFirst)
            {
                isFirst = false;
                LogFirstRound((DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds);
                warmingUp = warmup is null ? warmingUp : WarmUpSafelyAsync(warmup, stoppingToken);
            }

            await Task.Delay(delay, timeProvider, stoppingToken);
        }

        await warmingUp;
    }

    private async Task WarmUpSafelyAsync(IEnrichmentWarmup target, CancellationToken cancellationToken)
    {
        try
        {
            await target.WarmUpAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogWarmupFailed(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "First round of scores finished {Seconds:F1} s after the process started")]
    private partial void LogFirstRound(double seconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error during scoreboard poll")]
    private partial void LogPollCrashed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Background enrichment warmup failed; continuing normally")]
    private partial void LogWarmupFailed(Exception exception);
}
