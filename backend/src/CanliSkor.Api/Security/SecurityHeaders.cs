using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CanliSkor.Api.Security;

/// <summary>
/// The headers that tell a browser what our pages may do. The content security policy is the important one: scripts
/// run only from this site, so text that slipped into a page can't become one.
/// </summary>
public static partial class SecurityHeaders
{
    /// <summary>True lets the browser only report what the policy would block (in its console), to try out a change.</summary>
    private const string ReportOnlySetting = "Security:CspReportOnly";

    /// <summary>For answers that are data: nothing in them is ever to be shown or run as a page.</summary>
    private const string DataPolicy = "default-src 'none'; frame-ancestors 'none'";

    /// <summary>Where the pictures come from. Fonts and their style sheet are Google's.</summary>
    private static readonly string[] ImageHosts =
    [
        "https://a.espncdn.com", // crests, flags
        "https://ratings-images-prod.pulse.ea.com", "https://images.fotmob.com", "https://r2.thesportsdb.com",
        "https://www.thesportsdb.com", "https://img.a.transfermarkt.technology", // players
        "https://media.formula1.com", "https://upload.wikimedia.org", "https://thumb.wikimedia.org", // Formula 1
    ];

    public static IServiceCollection AddSecurityHeaders(this IServiceCollection services) =>
        // Half a year. Without subdomains and preload: those can't be taken back, and the name is Render's.
        services.AddHsts(options =>
        {
            options.MaxAge = TimeSpan.FromDays(180);
            options.IncludeSubDomains = false;
            options.Preload = false;
        });

    public static WebApplication UseSecurityHeaders(this WebApplication app)
    {
        if (app.Environment.IsProduction())
        {
            app.UseHsts();
        }

        var policyHeader = app.Configuration.GetValue(ReportOnlySetting, false) ? "Content-Security-Policy-Report-Only" : "Content-Security-Policy";
        var inlineScripts = InlineScriptHashes(app.Environment.WebRootFileProvider);
        app.Use((context, next) =>
        {
            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            headers[policyHeader] = IsData(context.Request.Path) ? DataPolicy : PagePolicy(context.Request, inlineScripts);
            return next();
        });

        return app;
    }

    private static bool IsData(PathString path) =>
        path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") || path.StartsWithSegments("/health");

    private static string PagePolicy(HttpRequest request, string inlineScripts)
    {
        // Older Safari doesn't count wss: as 'self', so the live connection is named.
        var socket = $"{(request.IsHttps ? "wss" : "ws")}://{request.Host.Value}";
        return "default-src 'self'"
            + $"; script-src 'self'{inlineScripts}"
            + "; style-src 'self'; font-src 'self'"
            + $"; img-src 'self' data: {string.Join(' ', ImageHosts)}"
            + $"; connect-src 'self' {socket}"
            + "; worker-src 'self'; manifest-src 'self'"
            + "; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'"
            + (request.IsHttps ? "; upgrade-insecure-requests" : "");
    }

    /// <summary>
    /// index.html sets the theme in a script of its own, before anything is drawn. It is allowed by its hash, taken
    /// from the very file that is served, so changing the script needs no change here.
    /// </summary>
    private static string InlineScriptHashes(Microsoft.Extensions.FileProviders.IFileProvider webRoot)
    {
        var page = webRoot.GetFileInfo("index.html");
        if (!page.Exists)
        {
            return "";
        }

        using var reader = new StreamReader(page.CreateReadStream(), Encoding.UTF8);
        return string.Concat(InlineScript().Matches(reader.ReadToEnd()).Select(script => $" '{HashOf(script.Groups["code"].Value)}'"));
    }

    /// <summary>A browser reads every line end as a plain one before it hashes.</summary>
    internal static string HashOf(string script) =>
        "sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script.ReplaceLineEndings("\n"))));

    // A script element without a src: what stands between its tags is the script.
    [GeneratedRegex(@"<script(?![^>]*\ssrc=)[^>]*>(?<code>.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex InlineScript();
}
