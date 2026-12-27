using CanliSkor.Core.Accounts;
using CanliSkor.Core.Security;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CanliSkor.Api.Security;

/// <summary>Whoever is signed in, for the endpoints that asked for it. The only place an account's id ever comes from.</summary>
/// <param name="Token">What the request came with, to end or replace exactly this session.</param>
public sealed record SignedIn(AccountSession Session, string Token);

/// <summary>
/// Finds out who a request is from. A browser has the session in a cookie that scripts can't read; it holds a random
/// value and nothing about the person. The Android app's pages come from another origin, where such a cookie wouldn't
/// be sent, so the app keeps the same kind of value in the phone's key store and sends it in a header.
/// <para>
/// Only the endpoints about accounts look at either. All others work the same for everybody, database or not.
/// </para>
/// </summary>
public static class SessionAccess
{
    /// <summary>"__Host-": the browser itself sees to it that the cookie is secure, for this host only and for every path.</summary>
    public const string CookieName = "__Host-canliskor-session";

    private const string Scheme = "Bearer ";

    /// <summary>
    /// True for the app's own pages. A browser writes the origin itself, so a page of the website can't pretend to be
    /// the app and get the session into its scripts.
    /// </summary>
    public static bool IsFromApp(HttpContext context) =>
        context.Request.Headers.Origin is [{ } origin]
        && SiteAccess.AppOrigins(context.RequestServices.GetRequiredService<IHostEnvironment>()).Contains(origin, StringComparer.OrdinalIgnoreCase);

    /// <summary>Looks the session up, if the request names one, and leaves it in <c>HttpContext.Features</c>.</summary>
    public static TBuilder WithSession<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            await FindAsync(context.HttpContext);
            return await next(context);
        });

    /// <summary>
    /// Refuses everybody who isn't signed in (401), and a browser's request that changes something without the
    /// session's token (403).
    /// </summary>
    public static TBuilder RequireSession<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            await FindAsync(context.HttpContext);
            if (context.HttpContext.Features.Get<SignedIn>() is not null)
            {
                return await next(context);
            }

            RemoveCookie(context.HttpContext);
            return Problem(StatusCodes.Status401Unauthorized, "signed_out");
        }).RequireCsrfToken();

    /// <summary>For endpoints behind <see cref="RequireSession"/>.</summary>
    public static SignedIn SignedIn(this HttpContext context) =>
        context.Features.Get<SignedIn>() ?? throw new InvalidOperationException("This endpoint needs RequireSession().");

    /// <summary>What the request names as its session, good or not.</summary>
    public static string? TokenOf(HttpContext context) => ReadToken(context).Token;

    public static void SetCookie(HttpContext context, SessionTicket ticket) =>
        context.Response.Cookies.Append(CookieName, ticket.Token, Attributes(ticket.Remembered ? ticket.ExpiresAt : null));

    public static void RemoveCookie(HttpContext context)
    {
        if (context.Request.Cookies.ContainsKey(CookieName))
        {
            context.Response.Cookies.Delete(CookieName, Attributes(null));
        }
    }

    public static ProblemHttpResult Problem(int status, string code) =>
        TypedResults.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code });

    // Without an expiry the browser forgets it when it is closed; the server's own time limits hold either way.
    private static CookieOptions Attributes(DateTimeOffset? expires) => new()
    {
        HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", Expires = expires,
    };

    private static (string? Token, bool IsCookie) ReadToken(HttpContext context)
    {
        if (context.Request.Headers.Authorization is [{ } header] && header.StartsWith(Scheme, StringComparison.Ordinal))
        {
            return (header[Scheme.Length..], false);
        }

        return (context.Request.Cookies[CookieName], true);
    }

    private static async Task FindAsync(HttpContext context)
    {
        var (token, isCookie) = ReadToken(context);
        if (string.IsNullOrEmpty(token)
            || await context.RequestServices.GetRequiredService<AccountService>().FindSessionAsync(token, context.RequestAborted) is not { } session)
        {
            return;
        }

        context.Features.Set(new SignedIn(session, token));
        if (isCookie)
        {
            // A browser adds the cookie by itself, whoever makes the request. It never adds the header.
            context.Features.Set(new CsrfSession(OpaqueToken.Hash(session.CsrfToken)));
        }
    }
}
