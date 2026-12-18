using CanliSkor.Core.Services;

namespace CanliSkor.Core.Tests.Services;

public sealed class OnDemandFetchGateTests
{
    [Fact]
    public async Task Same_key_is_serialized_while_different_keys_run_concurrently()
    {
        using var gate = new OnDemandFetchGate();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = Task.Run(async () =>
        {
            using (await gate.AcquireKeyAsync("match:1", CancellationToken.None))
            {
                entered.SetResult();
                await release.Task;
            }
        });

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // A different key must acquire immediately without waiting on match:1.
        using (await gate.AcquireKeyAsync("match:2", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(1)))
        {
        }

        // Another caller for the same key waits until the first finishes.
        var secondWait = gate.AcquireKeyAsync("match:1", CancellationToken.None);
        await Task.Delay(30);
        Assert.False(secondWait.IsCompleted);

        release.SetResult();
        await first;
        using (await secondWait.WaitAsync(TimeSpan.FromSeconds(2)))
        {
        }
    }
}
