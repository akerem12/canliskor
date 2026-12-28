using CanliSkor.Core.Polling;

namespace CanliSkor.Infrastructure.Http;

/// <summary>
/// How many requests a minute go to one data source from the whole server, whoever they are for. The limit per
/// visitor doesn't see that a hundred visitors ask at once; this does. The live scores have a share of their own.
/// Kept apart from the handler because IHttpClientFactory makes a new handler every few minutes.
/// </summary>
/// <param name="perMinute">For visitors' pages.</param>
/// <param name="livePerMinute">For polling and notifications (<see cref="LiveWork"/>); 0 if the source isn't used for them.</param>
internal sealed class RequestBudget(TimeProvider timeProvider, int perMinute, int livePerMinute = 0)
{
    private readonly Lock _lock = new();
    private readonly Queue<DateTimeOffset> _visitors = new();
    private readonly Queue<DateTimeOffset> _live = new();

    /// <param name="count">For work that is of no use unless all of its requests are sent.</param>
    /// <returns>False if none of them must be sent now.</returns>
    public bool TryTake(int count = 1)
    {
        var isLive = livePerMinute > 0 && LiveWork.IsCurrent;
        var (used, limit) = isLive ? (_live, livePerMinute) : (_visitors, perMinute);
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            while (used.TryPeek(out var oldest) && now - oldest >= TimeSpan.FromMinutes(1))
            {
                used.Dequeue();
            }

            if (used.Count + count > limit)
            {
                return false;
            }

            for (; count > 0; count--)
            {
                used.Enqueue(now);
            }

            return true;
        }
    }
}

/// <summary>Holds a client's requests to its <see cref="RequestBudget"/>. What is over fails at once, like a site that is down.</summary>
internal sealed class RequestBudgetHandler(RequestBudget budget) : DelegatingHandler
{
    /// <summary>Set on a request that whoever sends it has taken from the budget already.</summary>
    public static readonly HttpRequestOptionsKey<bool> IsTaken = new("budget-taken");

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        (request.Options.TryGetValue(IsTaken, out var isTaken) && isTaken) || budget.TryTake()
            ? base.SendAsync(request, cancellationToken)
            : throw new HttpRequestException(HttpRequestError.ConnectionError, $"The server has sent {request.RequestUri?.Host} enough requests for this minute.");
}
