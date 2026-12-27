using System.Net;

namespace CanliSkor.Infrastructure.Http;

/// <summary>
/// Refuses every request to an address that isn't allowed, and follows redirects itself so each step is checked
/// the same way. It sits closest to the network, behind retries, so nothing gets past it. The client's own
/// redirecting must be off (<see cref="HttpClientProtection"/> sees to that).
/// </summary>
internal sealed class AllowedHostsHandler(AllowedHosts allowed, int maxRedirects) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Check(request.RequestUri);
        var response = await base.SendAsync(request, cancellationToken);
        for (var followed = 0; IsRedirect(response) && request.Method == HttpMethod.Get; followed++)
        {
            var location = response.Headers.Location!;
            var from = response.RequestMessage?.RequestUri ?? request.RequestUri!;
            response.Dispose();
            if (followed == maxRedirects)
            {
                throw new HttpRequestException("Too many redirects.");
            }

            var target = new Uri(from, location);
            Check(target);

            var next = new HttpRequestMessage(HttpMethod.Get, target) { Version = request.Version, VersionPolicy = request.VersionPolicy };
            foreach (var header in request.Headers)
            {
                // Credentials were meant for the first host only.
                if (header.Key is not ("Authorization" or "Cookie" or "Host"))
                {
                    next.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            response = await base.SendAsync(next, cancellationToken);
            response.RequestMessage ??= next;
        }

        return response;
    }

    // The message leaves the address out: it may hold a key or a push subscription, and it ends up in the log. As a
    // failed connection, so nobody takes the request for one that may have arrived.
    private void Check(Uri? uri)
    {
        if (!allowed.Allow(uri))
        {
            throw new HttpRequestException(HttpRequestError.ConnectionError, $"Not calling {uri?.Host}: the address isn't one this client may use.");
        }
    }

    private static bool IsRedirect(HttpResponseMessage response) =>
        response.Headers.Location is not null
        && response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
}
