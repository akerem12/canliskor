using System.IO.Compression;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.ResponseCompression;

namespace CanliSkor.Api;

/// <summary>Response compression, problem details and limits on what a request may send.</summary>
public static class ApiHardening
{
    /// <summary>More than any request of ours needs. Kestrel's own 30 MB would let a few requests fill the memory.</summary>
    private const long MaxRequestBodyBytes = 64 * 1024;

    public static WebApplicationBuilder AddApiHardening(this WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
        });

        // What goes wrong is answered with a status and a trace id, which is in the log too; never with a stack trace.
        builder.Services.AddProblemDetails();

        // For the answers of the API, which are made anew all the time: quick rather than small, as the free host gives a
        // tenth of a processor. The site's files come compressed already, see StaticFrontend. (Cloudflare, in front of
        // Render, passes on what it gets: measured on 2026-12-27.)
        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<GzipCompressionProvider>();
        });
        builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);

        return builder;
    }

    /// <summary>
    /// Caps the request body of an endpoint; more is answered with 413. Routing applies it before the body is read,
    /// so it also holds for a body that doesn't say how long it is.
    /// </summary>
    public static TBuilder WithMaxRequestBodySize<TBuilder>(this TBuilder builder, long maxBytes)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new RequestSizeLimitAttribute(maxBytes));
}
