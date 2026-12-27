using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Infrastructure.Tests;

public class FailurePauseHandlerTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly Site _site = new();
    private readonly HttpClient _client;

    public FailurePauseHandlerTests() => _client = new HttpClient(
        new FailurePauseHandler(new FailurePause(_time), TimeSpan.FromMilliseconds(100), NullLogger<FailurePauseHandler>.Instance) { InnerHandler = _site });

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "application/json")]
    [InlineData(HttpStatusCode.Accepted, "application/json")]
    [InlineData(HttpStatusCode.OK, "text/html")]
    public async Task A_site_that_keeps_refusing_is_left_alone_for_a_while(HttpStatusCode status, string contentType)
    {
        _site.Answer = _ => Task.FromResult(Response(status, contentType));
        for (var i = 0; i < 3; i++)
        {
            await _client.GetAsync("https://site.test/");
        }

        await Assert.ThrowsAsync<HttpRequestException>(() => _client.GetAsync("https://site.test/"));
        Assert.Equal(3, _site.Requests);

        // After the pause one try is enough to know.
        _time.Advance(FailurePause.PauseFor);
        await _client.GetAsync("https://site.test/");
        await Assert.ThrowsAsync<HttpRequestException>(() => _client.GetAsync("https://site.test/"));
        Assert.Equal(4, _site.Requests);
    }

    /// <summary>Transfermarkt does this with its lists of players.</summary>
    [Fact]
    public async Task Json_labelled_as_a_web_page_is_no_failure_and_can_still_be_read()
    {
        _site.Answer = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[1]", new MediaTypeHeaderValue("text/html")),
        });

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal("[1]", await _client.GetStringAsync("https://site.test/"));
        }
    }

    [Fact]
    public async Task A_site_that_hangs_counts_as_failing()
    {
        _site.Answer = async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Response(HttpStatusCode.OK, "application/json");
        };

        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => _client.GetAsync("https://site.test/"));
        }

        Assert.Equal(3, _site.Requests);
    }

    [Fact]
    public async Task Unknown_ids_and_visitors_who_leave_are_no_failures()
    {
        _site.Answer = _ => Task.FromResult(Response(HttpStatusCode.NotFound, "text/html"));
        for (var i = 0; i < 5; i++)
        {
            await _client.GetAsync("https://site.test/");
        }

        // "You already have the latest" is an answer as well.
        _site.Answer = _ => Task.FromResult(Response(HttpStatusCode.NotModified, "application/json"));
        for (var i = 0; i < 5; i++)
        {
            await _client.GetAsync("https://site.test/");
        }

        _site.Answer = async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Response(HttpStatusCode.OK, "application/json");
        };
        for (var i = 0; i < 5; i++)
        {
            // Leaves while the site is still thinking. (By a timer this raced with the handler's own limit.)
            using var left = new CancellationTokenSource();
            var visit = _client.GetAsync("https://site.test/", left.Token);
            await left.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => visit);
        }

        _site.Answer = _ => Task.FromResult(Response(HttpStatusCode.OK, "application/json"));
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("https://site.test/")).StatusCode);
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string contentType) =>
        new(status) { Content = new StringContent(contentType == "text/html" ? "\n<!DOCTYPE html>" : "{}", new MediaTypeHeaderValue(contentType)) };

    private sealed class Site : HttpMessageHandler
    {
        public Func<CancellationToken, Task<HttpResponseMessage>> Answer { get; set; } = null!;

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Answer(cancellationToken);
        }
    }
}
