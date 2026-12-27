using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;

namespace CanliSkor.Api;

/// <summary>
/// Serves the built React app (frontend/dist, copied into wwwroot at publish time) from the same origin
/// as the API and hub, so production needs no CORS either. In development wwwroot is empty and Vite serves the UI.
/// </summary>
public static class StaticFrontend
{
    public static WebApplication UseStaticFrontend(this WebApplication app)
    {
        // Development: no build copied in, Vite serves the UI (and the static file middleware would only warn).
        if (!Directory.Exists(app.Environment.WebRootPath))
        {
            return app;
        }

        app.UseDefaultFiles();
        app.Use((context, next) =>
        {
            PreferSmallerCopy(context.Request, app.Environment.WebRootFileProvider);
            return next(context);
        });
        app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = new TypeOfOriginal(), OnPrepareResponse = SetHeaders });
        return app;
    }

    /// <summary>
    /// Publishing puts a well compressed copy or two beside every file ("app.js.br", "app.js.gz"). Sending those costs
    /// nothing, while compressing anew for every visitor would have to be quick, and so a good deal larger.
    /// </summary>
    private static readonly (string Encoding, string Extension)[] Copies = [("br", ".br"), ("gzip", ".gz")];

    private static void PreferSmallerCopy(HttpRequest request, IFileProvider files)
    {
        if (!request.Path.HasValue || !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)))
        {
            return;
        }

        var accepted = request.GetTypedHeaders().AcceptEncoding;
        foreach (var (encoding, extension) in Copies)
        {
            if (accepted.Any(known => known.Value.Equals(encoding, StringComparison.OrdinalIgnoreCase) && known.Quality != 0)
                && files.GetFileInfo(request.Path + extension).Exists)
            {
                request.Path += extension;
                return;
            }
        }
    }

    /// <summary>"app.js.br" is still a script.</summary>
    private sealed class TypeOfOriginal : IContentTypeProvider
    {
        private readonly FileExtensionContentTypeProvider _types = new();

        public bool TryGetContentType(string subpath, [MaybeNullWhen(false)] out string contentType)
        {
            var copy = Array.Find(Copies, known => subpath.EndsWith(known.Extension, StringComparison.Ordinal));
            return _types.TryGetContentType(copy.Extension is null ? subpath : subpath[..^copy.Extension.Length], out contentType);
        }
    }

    private static void SetHeaders(StaticFileResponseContext context)
    {
        var headers = context.Context.Response.Headers;
        headers[HeaderNames.Vary] = HeaderNames.AcceptEncoding;
        foreach (var (encoding, extension) in Copies)
        {
            if (context.File.Name.EndsWith(extension, StringComparison.Ordinal))
            {
                headers[HeaderNames.ContentEncoding] = encoding;
            }
        }

        // Vite puts a content hash in every file name under /assets: a changed file gets a new URL,
        // so these can be cached forever.
        if (context.Context.Request.Path.StartsWithSegments("/assets"))
        {
            headers[HeaderNames.CacheControl] = "public, max-age=31536000, immutable";
            return;
        }

        // index.html (and other unhashed files) must be revalidated, or users keep loading an old build
        // that points at assets which no longer exist.
        headers[HeaderNames.CacheControl] = "no-cache";
    }
}
