using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using CanliSkor.Core.Domain;
using CanliSkor.Infrastructure.Espn;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Infrastructure.Tests.Espn;

public sealed class EspnExpectedGoalsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly Source _source = new();
    private readonly RecordingLogger<EspnExpectedGoals> _log = new();
    private readonly EspnExpectedGoals _expectedGoals;

    public EspnExpectedGoalsTests() => _expectedGoals = new EspnExpectedGoals(_source, _time, _log);

    public void Dispose()
    {
        _expectedGoals.Dispose();
        _source.Dispose();
    }

    private static Match Match(MatchStatus status) =>
        new("77", "eng.1", Now.AddHours(-1), status, "50'", new Team("1", "Home", "Home", null), new Team("2", "Away", "Away", null), new Score(0, 0));

    /// <summary>Shots 1 to <paramref name="shots"/> and a corner.</summary>
    private static MatchTimeline Timeline(int shots) => new(TimelineSource.Commentary,
        [.. Enumerable.Range(1, shots).Select(i => new MatchAction(MatchActionType.ShotOffTarget, TeamSide.Home, $"{i}'", Id: $"{i}")), new MatchAction(MatchActionType.Corner, TeamSide.Home, "60'")],
        []);

    private async Task<List<double?>> Values(int shots, MatchStatus status = MatchStatus.Live) =>
        [.. (await _expectedGoals.AddAsync(Match(status), Timeline(shots))).Actions.Where(a => a.IsShot).Select(a => a.ExpectedGoals)];

    private List<string> AskedSince()
    {
        var asked = _source.Asked.Order(StringComparer.Ordinal).ToList();
        _source.Asked.Clear();
        return asked;
    }

    [Fact]
    public async Task Each_shot_is_asked_for_once_and_new_ones_as_they_come()
    {
        foreach (var i in Enumerable.Range(1, 6))
        {
            _source.Values[$"{i}"] = i / 10.0;
        }

        Assert.Equal([0.1, 0.2, 0.3, 0.4, 0.5], await Values(5));
        Assert.Equal(["1", "2", "3", "4", "5"], AskedSince());
        Assert.Equal("https://core.test/leagues/eng.1/events/77/competitions/77/plays/", _source.Path);

        await Values(5);
        Assert.Empty(AskedSince());

        Assert.Equal([0.1, 0.2, 0.3, 0.4, 0.5, 0.6], await Values(6));
        Assert.Equal(["6"], AskedSince());
    }

    [Fact]
    public async Task A_shot_without_a_value_stays_without_and_is_tried_again_later()
    {
        _source.Values["2"] = 0.2;
        _source.Values["3"] = 0;

        Assert.Equal([null, 0.2, null], await Values(3));
        AskedSince();
        await Values(3);
        Assert.Empty(AskedSince());

        _source.Values["1"] = 0.05;
        _time.Advance(EspnExpectedGoals.RetryAfter);
        Assert.Equal([0.05, 0.2, null], await Values(3));
        Assert.Equal(["1", "3"], AskedSince());
    }

    [Fact]
    public async Task Where_no_shot_has_a_value_only_a_few_are_asked_for()
    {
        Assert.All(await Values(20), Assert.Null);
        Assert.Equal(["18", "19", "20"], AskedSince());

        await Values(21);
        Assert.Empty(AskedSince());

        _time.Advance(EspnExpectedGoals.RetryAfter);
        await Values(21);
        Assert.Equal(["19", "20", "21"], AskedSince());
    }

    [Fact]
    public async Task After_the_match_the_corrected_values_replace_the_first_ones()
    {
        (_source.Values["1"], _source.Values["2"]) = (0.1, 0.2);
        await Values(2);
        AskedSince();

        _source.Values["1"] = 0.15;
        _source.Values.TryRemove("2", out _);
        Assert.Equal([0.15, 0.2], await Values(2, MatchStatus.Finished));
        Assert.Equal(["1", "2"], AskedSince());

        await Values(2, MatchStatus.Finished);
        Assert.Empty(AskedSince());

        // Some hours on, once more and for the last time.
        _time.Advance(EspnExpectedGoals.SettledAfter);
        await Values(2, MatchStatus.Finished);
        Assert.Equal(["1", "2"], AskedSince());
        _time.Advance(EspnExpectedGoals.RetryAfter);
        await Values(2, MatchStatus.Finished);
        Assert.Empty(AskedSince());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{}")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    [InlineData(HttpStatusCode.OK, "[]")]
    [InlineData(HttpStatusCode.OK, """{"expectedGoals":"0.3"}""")]
    [InlineData(HttpStatusCode.OK, """{"expectedGoals":7}""")]
    public async Task An_answer_that_makes_no_sense_leaves_the_shot_without_a_value(HttpStatusCode status, string body)
    {
        _source.Answer = () => new HttpResponseMessage(status) { Content = new StringContent(body) };

        Assert.All(await Values(3), Assert.Null);
    }

    [Fact]
    public async Task A_source_that_is_down_fails_nothing()
    {
        _source.Answer = () => throw new HttpRequestException("down");

        Assert.All(await Values(3), Assert.Null);
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task A_slow_source_is_not_waited_for_longer_than_a_few_seconds()
    {
        var slow = new TaskCompletionSource();
        _source.Before = () => slow.Task;
        _source.Values["1"] = 0.4;

        var request = Values(1);
        await _source.WasAsked;
        _time.Advance(EspnExpectedGoals.MaxWait);
        Assert.Equal([null], await request);

        slow.SetResult();
        Assert.Equal([0.4], await Values(1));
        Assert.Single(_source.Asked);
    }

    [Fact]
    public async Task Many_at_once_share_one_request_per_shot()
    {
        foreach (var i in Enumerable.Range(1, 8))
        {
            _source.Values[$"{i}"] = 0.1;
        }

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Values(8)));

        Assert.Equal(8, _source.Asked.Count);
    }

    private sealed class Source : HttpMessageHandler, IHttpClientFactory
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentDictionary<string, double> Values { get; } = new();

        public ConcurrentBag<string> Asked { get; } = [];

        public string? Path { get; private set; }

        public Func<HttpResponseMessage>? Answer { get; set; }

        public Func<Task>? Before { get; set; }

        public Task WasAsked => _asked.Task;

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("https://core.test/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var id = url[(url.LastIndexOf('/') + 1)..];
            Path = url[..^id.Length];
            Asked.Add(id);
            _asked.TrySetResult();
            if (Before is not null)
            {
                await Before();
            }

            return Answer?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Values.TryGetValue(id, out var value) ? $$"""{"id":"{{id}}","expectedGoals":{{value.ToString(CultureInfo.InvariantCulture)}}}""" : "{}"),
            };
        }
    }
}
