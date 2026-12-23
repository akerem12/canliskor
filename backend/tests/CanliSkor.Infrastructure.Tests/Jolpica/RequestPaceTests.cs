using System.Net;
using System.Net.Http.Headers;
using CanliSkor.Infrastructure.Jolpica;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Infrastructure.Tests.Jolpica;

public class RequestPaceTests
{
    private readonly FakeTimeProvider _time = new();

    [Fact]
    public void Requests_are_spaced_out_and_refused_when_the_queue_is_too_long()
    {
        var pace = new RequestPace(_time, maxPerHour: 100);

        Assert.Equal(TimeSpan.Zero, pace.Reserve());
        Assert.Equal(RequestPace.Gap, pace.Reserve());
        Assert.Equal(RequestPace.Gap * 2, pace.Reserve());

        while (pace.Reserve() is { } wait)
        {
            Assert.True(wait <= RequestPace.LongestWait);
        }

        _time.Advance(RequestPace.LongestWait * 2);
        Assert.Equal(TimeSpan.Zero, pace.Reserve());
    }

    [Fact]
    public void No_more_than_the_allowance_is_sent_in_an_hour()
    {
        var pace = new RequestPace(_time, maxPerHour: 2);
        pace.Reserve();
        _time.Advance(TimeSpan.FromMinutes(30));
        pace.Reserve();
        _time.Advance(TimeSpan.FromMinutes(29));
        Assert.Null(pace.Reserve());

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.NotNull(pace.Reserve());
        Assert.Null(pace.Reserve());
    }

    [Fact]
    public async Task A_short_break_is_waited_out_and_the_request_sent_again()
    {
        var site = new Site(HttpStatusCode.TooManyRequests, HttpStatusCode.OK) { RetryAfter = TimeSpan.FromSeconds(1) };
        using var client = Client(site);

        var answer = client.GetAsync("https://f1.test/");
        Assert.False(answer.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.OK, (await answer).StatusCode);
        Assert.Equal(2, site.Requests);
    }

    [Fact]
    public async Task A_long_break_is_respected_by_every_request()
    {
        var site = new Site(HttpStatusCode.TooManyRequests, HttpStatusCode.OK) { RetryAfter = TimeSpan.FromMinutes(10) };
        using var client = Client(site);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://f1.test/"));
        _time.Advance(TimeSpan.FromMinutes(9));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://f1.test/"));
        Assert.Equal(1, site.Requests);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("https://f1.test/")).StatusCode);
    }

    private HttpClient Client(Site site) => new(new RequestPaceHandler(new RequestPace(_time, 100), _time) { InnerHandler = site });

    private sealed class Site(params HttpStatusCode[] answers) : HttpMessageHandler
    {
        public required TimeSpan RetryAfter { get; init; }

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(answers[Requests++]);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(RetryAfter);
            }

            return Task.FromResult(response);
        }
    }
}
