using CanliSkor.Api.Hubs;

namespace CanliSkor.Api.Security;

/// <summary>
/// Which names the site answers to and which pages may use it. The website is served from this same origin and needs
/// no permission. The Android app's pages are loaded from the phone itself, so to the browser inside it every call
/// here is cross-origin: only the app's own origin is let in, never "any".
/// </summary>
public static class SiteAccess
{
    /// <summary>The names the site is reached by besides Render's own, such as a domain of its own.</summary>
    private const string HostsSetting = "Site:Hosts";

    /// <summary>The Android app's pages (Capacitor's default). The published app has no other.</summary>
    private const string AndroidOrigin = "https://localhost";

    /// <summary>While developing also Android with the http scheme and iOS.</summary>
    private static readonly string[] DevelopmentOrigins = [AndroidOrigin, "http://localhost", "capacitor://localhost"];

    private const string HubPolicy = "hub";

    // What the API's endpoints have and what the app sends. Anything new has to be added here to work in the app.
    private static readonly string[] ApiMethods = ["GET", "POST", "PUT", "PATCH", "DELETE"];
    private static readonly string[] ApiHeaders = ["Content-Type", "Authorization", Endpoints.PushEndpoints.SecretHeader, CsrfProtection.Header, Endpoints.MeEndpoints.ConnectionHeader];

    public static string[] AppOrigins(IHostEnvironment environment) =>
        environment.IsProduction() ? [AndroidOrigin] : DevelopmentOrigins;

    public static IServiceCollection AddSiteAccess(this IServiceCollection services, IHostEnvironment environment) =>
        services.AddCors(options =>
        {
            // No cookies: the app sends its session in a header (SessionAccess), and nobody else is let in.
            options.AddDefaultPolicy(policy => policy
                .WithOrigins(AppOrigins(environment))
                .WithMethods(ApiMethods)
                .WithHeaders(ApiHeaders)
                .WithExposedHeaders("Retry-After")
                .SetPreflightMaxAge(TimeSpan.FromHours(1)));

            // Apps installed before December 2026 connect "with credentials", which a browser only accepts from a
            // server that allows them. There are none to send; newer ones no longer ask.
            options.AddPolicy(HubPolicy, policy => policy
                .WithOrigins(AppOrigins(environment))
                .WithMethods("GET", "POST", "DELETE")
                .WithHeaders("Content-Type", "X-Requested-With", "X-SignalR-User-Agent")
                .AllowCredentials()
                .SetPreflightMaxAge(TimeSpan.FromHours(1)));
        });

    public static HubEndpointConventionBuilder RequireHubCors(this HubEndpointConventionBuilder builder) => builder.RequireCors(HubPolicy);

    /// <summary>
    /// Turns away requests for a name that isn't ours, once the names are known (on Render they are). The health check
    /// is let through whatever it calls us: it says nothing, and a refusal would take the site down.
    /// </summary>
    public static WebApplication UseKnownHosts(this WebApplication app)
    {
        var hosts = new HashSet<string>(app.Configuration.GetSection(HostsSetting).Get<string[]>() ?? [], StringComparer.OrdinalIgnoreCase);
        if (app.Configuration["RENDER_EXTERNAL_HOSTNAME"] is { Length: > 0 } onRender)
        {
            hosts.Add(onRender);
        }

        if (hosts.Count == 0)
        {
            return app;
        }

        app.Use((context, next) =>
        {
            if (hosts.Contains(context.Request.Host.Host) || context.Request.Path == "/health")
            {
                return next();
            }

            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return Task.CompletedTask;
        });

        return app;
    }

    /// <summary>
    /// Refuses what another site's page sends: anything that changes something, and any connection to the hub. CORS
    /// alone doesn't: it keeps such a page from reading the answer, not from sending, and a WebSocket isn't covered
    /// by it at all. A browser always names the page's origin on these; what isn't a browser has no other site's
    /// visitor to act for.
    /// </summary>
    public static WebApplication UseOriginCheck(this WebApplication app)
    {
        var origins = new HashSet<string>(AppOrigins(app.Environment), StringComparer.OrdinalIgnoreCase);
        app.Use((context, next) =>
        {
            var request = context.Request;
            var matters = request.Path.StartsWithSegments(LiveScoresHub.Path)
                || !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method));
            if (!matters || request.Headers.Origin is not { Count: > 0 } origin)
            {
                return next();
            }

            if (origin.Count == 1 && (origins.Contains(origin[0]!) || IsThisSite(origin[0], request.Host)))
            {
                return next();
            }

            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        });

        return app;
    }

    private static bool IsThisSite(string? origin, HostString host) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && uri.Scheme is "https" or "http"
        && string.Equals(uri.Authority, host.Value, StringComparison.OrdinalIgnoreCase);
}
