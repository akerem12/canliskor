using System.Net.Http.Json;
using System.Text.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.Wikipedia;

/// <summary>
/// The main picture of articles in the English Wikipedia. Drivers only get freely licensed ones; a constructor's is
/// usually its logo, which is a trademark, shown like a club's crest.
/// </summary>
internal sealed class WikipediaPictureProvider(IHttpClientFactory httpClients) : IFormula1PictureProvider
{
    public const string HttpClientName = "wikipedia";

    public const string BaseUrl = "https://en.wikipedia.org/w/api.php";

    /// <summary>The most articles the API takes at a time.</summary>
    private const int BatchSize = 50;

    /// <summary>In pixels; one of the few widths Wikipedia keeps ready.</summary>
    private const int Width = 330;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public Task<IReadOnlyDictionary<string, F1Picture>> GetPhotosAsync(IReadOnlyCollection<string> articles, CancellationToken cancellationToken = default) =>
        GetAsync(articles, "free", sameSubject: SharesAWord, cancellationToken);

    public Task<IReadOnlyDictionary<string, F1Picture>> GetLogosAsync(IReadOnlyCollection<string> articles, CancellationToken cancellationToken = default) =>
        GetAsync(articles, "any", sameSubject: (_, _) => true, cancellationToken);

    /// <param name="sameSubject">Whether the article a title leads to is still about what was asked for.</param>
    private async Task<IReadOnlyDictionary<string, F1Picture>> GetAsync(
        IReadOnlyCollection<string> articles, string license, Func<string, string, bool> sameSubject, CancellationToken cancellationToken)
    {
        var client = httpClients.CreateClient(HttpClientName);
        var pictures = new Dictionary<string, F1Picture>();
        foreach (var batch in articles.Chunk(BatchSize))
        {
            var query = await GetBatchAsync(client, batch, license, cancellationToken);
            var pages = (query.Pages ?? []).Where(p => p.Title is not null).ToDictionary(p => p.Title!);
            var moved = (query.Normalized ?? []).Concat(query.Redirects ?? []).DistinctBy(m => m.From).ToDictionary(m => m.From, m => m.To);
            foreach (var article in batch)
            {
                var title = article;
                for (var i = 0; i < 3 && moved.TryGetValue(title, out var to); i++)
                {
                    title = to;
                }

                if (pages.GetValueOrDefault(title) is { Thumbnail.Source: { } source, PageImage: { } file }
                    && Uri.TryCreate(source, UriKind.Absolute, out var url)
                    && url.Scheme == Uri.UriSchemeHttps
                    && sameSubject(article, title))
                {
                    pictures[article] = new F1Picture(
                        url.GetLeftPart(UriPartial.Path), $"https://en.wikipedia.org/wiki/File:{Uri.EscapeDataString(file)}");
                }
            }
        }

        return pictures;
    }

    private static async Task<WikipediaQuery> GetBatchAsync(HttpClient client, string[] articles, string license, CancellationToken cancellationToken)
    {
        var url = $"{BaseUrl}?action=query&format=json&formatversion=2&redirects=1&prop=pageimages&piprop=thumbnail%7Cname"
            + $"&pithumbsize={Width}&pilicense={license}&pilimit={BatchSize}&titles={Uri.EscapeDataString(string.Join('|', articles))}";
        try
        {
            var response = await client.GetFromJsonAsync<WikipediaResponse>(url, JsonOptions, cancellationToken);
            // Without "query" it is an error, which also comes as a 200.
            return response?.Query ?? throw new Formula1DataProviderException("Wikipedia returned no pictures.");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested
            && ex is HttpRequestException or JsonException or TaskCanceledException or NotSupportedException)
        {
            throw new Formula1DataProviderException("Failed to fetch pictures from Wikipedia.", ex);
        }
    }

    /// <summary>A little-known driver's title may lead to a list or a race, with somebody else's picture.</summary>
    private static bool SharesAWord(string asked, string found) =>
        asked.Split(' ').Where(w => w.Length > 2 && w[0] != '(').Any(w => found.Contains(w, StringComparison.OrdinalIgnoreCase));

    private sealed record WikipediaResponse(WikipediaQuery? Query);

    private sealed record WikipediaQuery(IReadOnlyList<WikipediaMove>? Normalized, IReadOnlyList<WikipediaMove>? Redirects, IReadOnlyList<WikipediaPage>? Pages);

    private sealed record WikipediaMove(string From, string To);

    private sealed record WikipediaPage(string? Title, WikipediaThumbnail? Thumbnail, string? PageImage);

    private sealed record WikipediaThumbnail(string? Source);
}
