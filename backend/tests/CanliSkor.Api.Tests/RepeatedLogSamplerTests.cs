using CanliSkor.Api.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Api.Tests;

public class RepeatedLogSamplerTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly RepeatedLogSampler _sampler;

    public RepeatedLogSamplerTests() => _sampler = new RepeatedLogSampler(_time);

    [Fact]
    public void The_same_warning_is_logged_a_few_times_and_again_after_a_while()
    {
        // Another match every time, but the same thing going wrong.
        Assert.Equal(RepeatedLogSampler.Allowed, Enumerable.Range(0, 100).Count(i => Log(LogLevel.Warning, "Loading", $"match {i}")));

        _time.Advance(RepeatedLogSampler.Window);

        Assert.True(Log(LogLevel.Warning, "Loading", "match 101"));
    }

    [Fact]
    public void Other_problems_are_not_held_back_by_it()
    {
        for (var i = 0; i < 100; i++)
        {
            Log(LogLevel.Warning, "Loading", "x");
        }

        Assert.True(Log(LogLevel.Warning, "Saving", "x"));
        Assert.True(Log(LogLevel.Warning, "Loading", "x", new TimeoutException()));
    }

    [Theory]
    [InlineData(LogLevel.Information)]
    [InlineData(LogLevel.Critical)]
    public void What_is_no_repeated_problem_is_always_logged(LogLevel level) =>
        Assert.All(Enumerable.Range(0, 100), _ => Assert.True(Log(level, "Something", "x")));

    private bool Log(LogLevel level, string eventName, string text, Exception? exception = null) =>
        _sampler.ShouldSample(new LogEntry<string>(level, "Category", new EventId(7, eventName), text, exception, (state, _) => state));
}
