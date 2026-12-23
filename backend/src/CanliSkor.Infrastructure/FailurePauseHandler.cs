using System.Net;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Infrastructure;

/// <summary>
/// Whether a site is being left alone after failing several times in a row. Kept apart from the handler because
/// IHttpClientFactory makes a new handler every few minutes.
/// </summary>
internal sealed class FailurePause(TimeProvider timeProvider)
{
    public const int FailuresBeforePause = 3;

    public static readonly TimeSpan PauseFor = TimeSpan.FromMinutes(15);

    private readonly Lock _lock = new();
    private int _failures;
    private DateTimeOffset _until = DateTimeOffset.MinValue;

    public bool IsPaused
    {
        get
        {
            lock (_lock)
            {
                return timeProvider.GetUtcNow() < _until;
            }
        }
    }

    public void Succeeded()
    {
        lock (_lock)
        {
            _failures = 0;
        }
    }

    /// <returns>True if this failure starts a pause. After one, a single failure starts the next.</returns>
    public bool Failed()
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            if (++_failures < FailuresBeforePause || now < _until)
            {
                return false;
            }

            _until = now + PauseFor;
            return true;
        }
    }
}

/// <summary>
/// For a site the app can do without: when it refuses or doesn't answer, requests to it fail at once for a while
/// instead of each waiting for the same outcome.
/// </summary>
internal sealed partial class FailurePauseHandler(FailurePause pause, TimeSpan timeout, ILogger<FailurePauseHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var host = request.RequestUri?.Host;
        if (pause.IsPaused)
        {
            throw new HttpRequestException($"{host} is left alone after repeated failures.");
        }

        // A timeout of its own, to tell a site that hangs from a visitor who left.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            var response = await base.SendAsync(request, limit.Token);
            if (await IsRefusalAsync(response, limit.Token))
            {
                Failed(host, $"{(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType}");
            }
            else
            {
                pause.Succeeded();
            }

            return response;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            Failed(host, "no answer in time");
            throw new HttpRequestException($"{host} didn't answer in time.", ex);
        }
        catch (HttpRequestException ex)
        {
            Failed(host, ex.HttpRequestError.ToString());
            throw;
        }
    }

    /// <summary>
    /// An unknown id (404) and "not changed" (304) are answers; a 202 or a web page where data belongs is a bot check. The content decides
    /// whether it is a web page: Transfermarkt sends some of its JSON labelled as HTML.
    /// </summary>
    private static async Task<bool> IsRefusalAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NotModified)
        {
            return false;
        }

        if (!response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.Accepted)
        {
            return true;
        }

        if (response.Content.Headers.ContentType?.MediaType != "text/html")
        {
            return false;
        }

        // Buffered, so whoever asked can still read it.
        await response.Content.LoadIntoBufferAsync(cancellationToken);
        return (await response.Content.ReadAsStringAsync(cancellationToken)).AsSpan().TrimStart().StartsWith("<");
    }

    private void Failed(string? host, string reason)
    {
        if (pause.Failed())
        {
            LogPaused(host, FailurePause.PauseFor, reason);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Host} keeps failing ({Reason}); no requests to it for {Pause}")]
    private partial void LogPaused(string? host, TimeSpan pause, string reason);
}
