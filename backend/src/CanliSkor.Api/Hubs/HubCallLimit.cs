using System.Threading.RateLimiting;
using Microsoft.AspNetCore.SignalR;

namespace CanliSkor.Api.Hubs;

/// <summary>
/// Limits how often one connection may call the hub. The page calls once when it connects (an app installed before
/// 2027 once per league) and once or twice per page after that; the limit per request doesn't see any of it, since it all runs over one connection.
/// </summary>
internal sealed class HubCallLimit : IHubFilter
{
    internal const int Burst = 60;

    private static readonly object Key = new();

    public Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        context.Context.Items[Key] = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = Burst,
            TokensPerPeriod = 20,
            ReplenishmentPeriod = TimeSpan.FromSeconds(10),
            QueueLimit = 0,
            // No timer for every connection: it is worked out when the next call comes.
            AutoReplenishment = false,
        });
        return next(context);
    }

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext context, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (context.Context.Items[Key] is TokenBucketRateLimiter limiter)
        {
            limiter.TryReplenish();
            using var lease = limiter.AttemptAcquire();
            if (!lease.IsAcquired)
            {
                throw new HubException("Too many calls on this connection. Please slow down.");
            }
        }

        return await next(context);
    }

    public async Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception, Func<HubLifetimeContext, Exception?, Task> next)
    {
        try
        {
            await next(context, exception);
        }
        finally
        {
            (context.Context.Items[Key] as TokenBucketRateLimiter)?.Dispose();
        }
    }
}
