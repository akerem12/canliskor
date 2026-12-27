using CanliSkor.Core.Security;

namespace CanliSkor.Api.Security;

/// <summary>
/// The session a request's cookie stands for; <see cref="SessionAccess"/> puts this on <c>HttpContext.Features</c>.
/// </summary>
/// <param name="CsrfTokenHash">The hash of the token that was given to the session's own page.</param>
public sealed record CsrfSession(string CsrfTokenHash);

/// <summary>
/// For endpoints that act on a session cookie. A browser sends the cookie along whatever page makes the request,
/// so the page also has to show a token it was given, in a header another site's page can't set. A second line behind
/// the cookie's SameSite and <see cref="SiteAccess.UseOriginCheck"/>. Reading needs no token: another site's page
/// can't see the answer.
/// </summary>
public static class CsrfProtection
{
    public const string Header = "X-CSRF-Token";

    /// <summary>Refuses a request with a session (403) unless it has that session's token.</summary>
    public static TBuilder RequireCsrfToken<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
            IsAllowed(context.HttpContext)
                ? await next(context)
                : TypedResults.Problem(
                    "The page is out of date; reload it and try again.",
                    statusCode: StatusCodes.Status403Forbidden,
                    extensions: new Dictionary<string, object?> { ["code"] = "csrf" }));

    internal static bool IsAllowed(HttpContext context) =>
        HttpMethods.IsGet(context.Request.Method)
        || HttpMethods.IsHead(context.Request.Method)
        || context.Features.Get<CsrfSession>() is not { } session
        || (context.Request.Headers[Header] is [{ } token] && OpaqueToken.Matches(token, session.CsrfTokenHash));
}
