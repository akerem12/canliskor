using CanliSkor.Infrastructure.Http;

namespace CanliSkor.Infrastructure.Espn;

/// <summary>
/// ESPN's Core API answers with addresses to ask next ("$ref", written with http). Only ones on that API are ever
/// followed; anything else is treated as if it weren't there, so it neither gets called nor counts as a failure.
/// </summary>
internal static class EspnRef
{
    public const string CoreHost = "sports.core.api.espn.com";

    private static readonly AllowedHosts Core = new(CoreHost);

    /// <returns>The address with https; null if it isn't one of ESPN's Core API.</returns>
    public static string? Follow(string? reference)
    {
        if (!Uri.TryCreate(reference, UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (uri.Scheme == Uri.UriSchemeHttp && uri.IsDefaultPort)
        {
            uri = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
        }

        return Core.Allow(uri) ? uri.AbsoluteUri : null;
    }
}
