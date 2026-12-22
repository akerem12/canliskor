using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;

namespace CanliSkor.Api;

/// <summary>
/// Cross-cutting HTTP hardening: Brotli/Gzip response compression, security response headers,
/// proxy-aware client IP forwarding (for Render), and per-IP rate limiting on write and on-demand endpoints.
/// </summary>
public static class ApiHardening
{
    public const string PushRateLimitPolicy = "push";
    public const string OnDemandRateLimitPolicy = "on-demand";

    public static IServiceCollection AddApiHardening(this IServiceCollection services)
    {
        services.AddProblemDetails();

        // Compress JSON responses and static assets with lightweight Gzip; Cloudflare handles edge Brotli on Render,
        // avoiding double-Brotli CPU pressure on Render's 0.1 vCPU free tier.
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["image/svg+xml", "application/manifest+json"]);
        });
        services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);

        // Render terminates TLS at its reverse proxy and forwards the client IP in X-Forwarded-For.
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 2;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                await Results.Problem(
                    title: "Too many requests",
                    detail: "Please slow down and try again shortly.",
                    statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(context.HttpContext);
            };

            options.AddPolicy(PushRateLimitPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: ClientKey(context),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 30,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true,
                    }));

            options.AddPolicy(OnDemandRateLimitPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: ClientKey(context),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 120,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true,
                    }));
        });

        return services;
    }

    public static WebApplication UseSecurityHeaders(this WebApplication app)
    {
        app.Use(static (context, next) =>
        {
            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
            return next();
        });

        return app;
    }

    /// <summary>Caps the request body size on a single endpoint (e.g. push subscription payloads).</summary>
    public static TBuilder WithMaxRequestBodySize<TBuilder>(this TBuilder builder, long maxBytes)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (context, next) =>
        {
            if (context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
            {
                feature.MaxRequestBodySize = maxBytes;
            }

            if (context.HttpContext.Request.ContentLength is { } length && length > maxBytes)
            {
                return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            return await next(context);
        });

        return builder;
    }

    /// <summary>
    /// The visitor's address. On Render (which sets <c>RENDER</c>) every request comes through Cloudflare, which puts
    /// the address in <c>CF-Connecting-IP</c> and overwrites whatever the client sent there; the connection's own
    /// address is that of a proxy, another one for each connection. Anywhere else the header could be made up.
    /// </summary>
    private static string ClientKey(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (context.RequestServices.GetRequiredService<IConfiguration>().GetValue("RENDER", false)
            && IPAddress.TryParse(context.Request.Headers["CF-Connecting-IP"], out var visitor))
        {
            address = visitor;
        }

        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        // One IPv6 household has a whole /64 to pick addresses from.
        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexString(address.GetAddressBytes(), 0, 8)
            : address.ToString();
    }
}
