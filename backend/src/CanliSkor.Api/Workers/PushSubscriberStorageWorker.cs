using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Accounts;
using CanliSkor.Core.Notifications;

namespace CanliSkor.Api.Workers;

/// <summary>
/// Keeps memory and database in step. At startup it brings the stored subscribers back, beside the rest of the
/// startup, so a database that is asleep or unreachable never keeps the site from coming up. After that it writes
/// what couldn't be written when it changed. With nothing to write it doesn't touch the database, which may sleep.
/// </summary>
internal sealed partial class PushSubscriberStorageWorker(
    PushSubscriberRegistry registry,
    TimeProvider timeProvider,
    ILogger<PushSubscriberStorageWorker> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(30);

    /// <summary>Each attempt wakes the database up, and the free plan counts the hours it is awake.</summary>
    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retry = FirstRetry;
        int? count;
        while ((count = await registry.LoadAsync(stoppingToken)) is null)
        {
            await Task.Delay(retry, timeProvider, stoppingToken);
            retry = Longer(retry);
        }

        LogLoaded(count.Value);

        retry = FirstRetry;
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(retry, timeProvider, stoppingToken);
            if (!registry.HasPending)
            {
                retry = FirstRetry;
            }
            else if (await registry.FlushPendingAsync(stoppingToken))
            {
                LogFlushed();
                retry = FirstRetry;
            }
            else
            {
                retry = Longer(retry);
            }
        }
    }

    private static TimeSpan Longer(TimeSpan retry) => retry * 2 < LongestRetry ? retry * 2 : LongestRetry;

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded {Count} stored notification subscribers")]
    private partial void LogLoaded(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Subscription changes that were waiting are now in the database")]
    private partial void LogFlushed();
}

internal static partial class PushSubscriberStorageExtensions
{
    /// <summary>A live site without a database works, but every restart forgets who wanted to be notified.</summary>
    public static void WarnIfSubscribersAreLost(this WebApplication app)
    {
        if (app.Environment.IsProduction() && !app.Services.GetRequiredService<IPushSubscriberStore>().IsPersistent)
        {
            LogNotKept(app.Logger);
        }
    }

    /// <summary>With a database there could be accounts; whoever forgot the key should find out why there are none.</summary>
    public static void WarnIfThereAreNoAccounts(this WebApplication app)
    {
        if (app.Services.GetRequiredService<IPushSubscriberStore>().IsPersistent
            && !app.Services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IAccountStore)))
        {
            LogNoAccounts(app.Logger);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Encryption__Key is not set: push addresses are stored as they are, and the site offers no accounts")]
    private static partial void LogNoAccounts(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DATABASE_URL is not set: notification subscribers are kept in memory only and lost with every restart")]
    private static partial void LogNotKept(ILogger logger);
}
