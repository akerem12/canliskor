using CanliSkor.Core.Polling;
using CanliSkor.Core.Services;
using Microsoft.Extensions.Time.Testing;

namespace CanliSkor.Core.Tests.Services;

public class ProviderMissesTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly ProviderMisses _misses;

    public ProviderMissesTests() => _misses = new ProviderMisses(_time);

    /// <summary>A provider that never answers; it only stops when nobody waits any more.</summary>
    private static async Task<string?> Hangs(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return "new";
    }

    [Fact]
    public async Task Whoever_can_be_shown_a_copy_is_not_kept_waiting_and_the_next_one_not_at_all()
    {
        var answer = _misses.LoadOrCopyAsync("detail", "copy", Hangs, CancellationToken.None);
        Assert.False(answer.IsCompleted);

        _time.Advance(ProviderMisses.PatienceWithCopy);

        Assert.Equal("copy", await answer.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(_misses.FailedLately("detail"));
        Assert.False(_misses.RefusedLately("detail"));
    }

    [Fact]
    public async Task Without_a_copy_and_for_live_scores_there_is_nothing_to_do_but_wait()
    {
        using var over = new CancellationTokenSource();
        var first = _misses.LoadOrCopyAsync<string>("detail", null, Hangs, over.Token);
        Task<string?> live;
        using (LiveWork.Begin())
        {
            live = _misses.LoadOrCopyAsync("detail", "copy", Hangs, over.Token);
        }

        _time.Advance(ProviderMisses.PatienceWithCopy * 5);
        Assert.False(first.IsCompleted);
        Assert.False(live.IsCompleted);

        await over.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => live);
    }

    [Fact]
    public async Task A_visitor_who_leaves_is_no_failure_of_the_provider()
    {
        using var visitor = new CancellationTokenSource();
        var answer = _misses.LoadOrCopyAsync("detail", "copy", Hangs, visitor.Token);

        await visitor.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer);
        Assert.False(_misses.FailedLately("detail"));
    }
}
