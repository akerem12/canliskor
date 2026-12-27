using System.Net;
using System.Text;

namespace CanliSkor.Api.Tests;

/// <summary>On a real server: the in-memory one has no limit on bodies to begin with.</summary>
public sealed class RequestSizeTests : IDisposable
{
    private const int PushLimit = 32 * 1024;

    private readonly MatchEndpointsTests.Factory _factory = new();
    private readonly HttpClient _client;

    public RequestSizeTests()
    {
        _factory.UseKestrel(0);
        _client = _factory.CreateClient();
    }

    public void Dispose() => _factory.Dispose();

    [Theory]
    [InlineData("POST", "/api/push/subscriptions", false)]
    [InlineData("POST", "/api/push/subscriptions", true)]
    [InlineData("PUT", "/api/push/subscriptions/6f1c2f0e-0000-4000-8000-000000000000", false)]
    [InlineData("PUT", "/api/push/subscriptions/6f1c2f0e-0000-4000-8000-000000000000", true)]
    public async Task A_body_that_is_too_large_is_refused_whether_it_says_so_or_not(string method, string url, bool chunked)
    {
        using var tooLarge = await SendAsync(method, url, PushLimit + 1, chunked);
        // In chunks, the few characters around each chunk count as well.
        using var fits = await SendAsync(method, url, chunked ? PushLimit - 100 : PushLimit, chunked);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        // Read and found wanting: the limit let it through.
        Assert.Equal(HttpStatusCode.BadRequest, fits.StatusCode);
    }

    private Task<HttpResponseMessage> SendAsync(string method, string url, int bytes, bool chunked)
    {
        var json = $$"""{"endpoint":"{{new string('a', bytes - 15)}}"}""";
        Assert.Equal(bytes, json.Length);
        var request = new HttpRequestMessage(new HttpMethod(method), url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (chunked)
        {
            request.Content.Headers.ContentLength = null;
            request.Headers.TransferEncodingChunked = true;
        }

        return _client.SendAsync(request);
    }
}
