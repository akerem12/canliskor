namespace CanliSkor.Infrastructure.Http;

/// <summary>
/// The addresses one of our HTTP clients may call: https, the usual port, and the named hosts. Some addresses come
/// out of another site's answers or from a visitor's browser; without this, whoever controls those could make the
/// server call anything, its own network included.
/// </summary>
/// <param name="hosts">Whole names ("api.example.org"), or a leading dot for everything below one (".example.org").</param>
internal sealed class AllowedHosts(params string[] hosts)
{
    public bool Allow(Uri? uri) =>
        uri is { IsAbsoluteUri: true }
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && hosts.Any(host => host.StartsWith('.')
            ? uri.Host.Length > host.Length && uri.Host.EndsWith(host, StringComparison.OrdinalIgnoreCase)
            : uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
}
