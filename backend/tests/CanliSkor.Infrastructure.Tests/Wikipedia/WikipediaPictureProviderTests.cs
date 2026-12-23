using System.Net;
using CanliSkor.Core.Abstractions;
using CanliSkor.Infrastructure.Wikipedia;

namespace CanliSkor.Infrastructure.Tests.Wikipedia;

public class WikipediaPictureProviderTests
{
    private const string Answer = """
        {"batchcomplete":true,"query":{
          "normalized":[{"fromencoded":false,"from":"lewis Hamilton","to":"Lewis Hamilton"}],
          "redirects":[{"from":"Andrea Kimi Antonelli","to":"Kimi Antonelli"},{"from":"Little Known","to":"1952 Indianapolis 500"}],
          "pages":[
            {"title":"Lewis Hamilton","thumbnail":{"source":"https://thumb.wikimedia.org/a/330px-Lewis_%28x%29.jpg?utm_source=api","width":320,"height":427},"pageimage":"Lewis_(x).jpg"},
            {"title":"Kimi Antonelli","thumbnail":{"source":"https://thumb.wikimedia.org/a/330px-Kimi.jpg","width":320,"height":454},"pageimage":"Kimi.jpg"},
            {"title":"1952 Indianapolis 500","thumbnail":{"source":"https://thumb.wikimedia.org/a/330px-Somebody.jpg","width":320,"height":454},"pageimage":"Somebody.jpg"},
            {"title":"No Picture"},{"title":"No Article","missing":true}]}}
        """;

    private readonly Site _site = new();
    private readonly WikipediaPictureProvider _provider;

    public WikipediaPictureProviderTests() => _provider = new WikipediaPictureProvider(_site);

    [Fact]
    public async Task Photos_go_by_the_title_asked_for_and_name_their_page()
    {
        var photos = await _provider.GetPhotosAsync(["lewis Hamilton", "Andrea Kimi Antonelli", "Little Known", "No Picture", "No Article"]);

        // Not somebody else's, from the race an unknown driver's title leads to.
        Assert.Equal(["Andrea Kimi Antonelli", "lewis Hamilton"], photos.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal("https://thumb.wikimedia.org/a/330px-Lewis_%28x%29.jpg", photos["lewis Hamilton"].Url);
        Assert.Equal("https://en.wikipedia.org/wiki/File:Lewis_%28x%29.jpg", photos["lewis Hamilton"].PageUrl);
        Assert.Contains("pilicense=free", Assert.Single(_site.Requests));
    }

    [Fact]
    public async Task Many_articles_are_asked_for_fifty_at_a_time()
    {
        await _provider.GetLogosAsync([.. Enumerable.Range(0, 101).Select(i => $"Team {i}")]);

        Assert.Equal(3, _site.Requests.Count);
        Assert.All(_site.Requests, r => Assert.Contains("pilicense=any", r));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "")]
    [InlineData(HttpStatusCode.OK, """{"error":{"code":"ratelimited"}}""")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    public async Task Failures_are_the_providers_failure(HttpStatusCode status, string body)
    {
        (_site.Status, _site.Body) = (status, body);
        await Assert.ThrowsAsync<Formula1DataProviderException>(() => _provider.GetPhotosAsync(["Lewis Hamilton"]));
    }

    private sealed class Site : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Requests { get; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string Body { get; set; } = Answer;

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.Query);
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body) });
        }
    }
}
