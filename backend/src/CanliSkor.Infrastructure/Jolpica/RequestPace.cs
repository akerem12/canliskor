using System.Net;

namespace CanliSkor.Infrastructure.Jolpica;

/// <summary>
/// Keeps the requests to a site under its limits: evenly spaced, and no more than so many an hour. Kept apart from the
/// handler because IHttpClientFactory makes a new handler every few minutes.
/// </summary>
internal sealed class RequestPace(TimeProvider timeProvider, int maxPerHour)
{
    /// <summary>The documented 4 a second is refused now and then at 3; at 2 it never was.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(500);

    /// <summary>Nobody waits longer than this for their turn; they are told no instead.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private readonly Queue<DateTimeOffset> _lastHour = new();
    private DateTimeOffset _next = DateTimeOffset.MinValue;

    /// <returns>How long to wait before sending; null if the request must not be sent.</returns>
    public TimeSpan? Reserve()
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            while (_lastHour.TryPeek(out var oldest) && now - oldest >= TimeSpan.FromHours(1))
            {
                _lastHour.Dequeue();
            }

            var at = _next > now ? _next : now;
            if (_lastHour.Count >= maxPerHour || at - now > LongestWait)
            {
                return null;
            }

            _lastHour.Enqueue(at);
            _next = at + Gap;
            return at - now;
        }
    }

    /// <summary>The site asked for a break: nothing is sent before it is over.</summary>
    public void HoldFor(TimeSpan time)
    {
        lock (_lock)
        {
            var until = timeProvider.GetUtcNow() + time;
            _next = until > _next ? until : _next;
        }
    }
}

/// <summary>Sends requests at the <see cref="RequestPace"/>, and once more after a 429 if the site wants only a short break.</summary>
internal sealed class RequestPaceHandler(RequestPace pace, TimeProvider timeProvider) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await WaitForTurnAsync(cancellationToken);
        var response = await base.SendAsync(request, cancellationToken);
        if (!HoldIfThrottled(response))
        {
            return response;
        }

        response.Dispose();
        await WaitForTurnAsync(cancellationToken);
        response = await base.SendAsync(request, cancellationToken);
        HoldIfThrottled(response);
        return response;
    }

    private bool HoldIfThrottled(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.TooManyRequests)
        {
            return false;
        }

        var retryAfter = response.Headers.RetryAfter;
        pace.HoldFor(retryAfter?.Delta ?? retryAfter?.Date - timeProvider.GetUtcNow() ?? TimeSpan.FromSeconds(1));
        return true;
    }

    private async Task WaitForTurnAsync(CancellationToken cancellationToken)
    {
        var wait = pace.Reserve() ?? throw new HttpRequestException("Too many requests to the site already; not sending another.");
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, timeProvider, cancellationToken);
        }
    }
}
