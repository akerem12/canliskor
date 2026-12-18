namespace CanliSkor.Core.Notifications;

/// <summary>
/// Lets the poller wake the notifier the moment a scoreboard changes (a goal, kickoff, half time), instead of
/// the change waiting for the notifier's next regular round. Raising it while nobody waits is kept for the next
/// wait, so a change during a round is never missed.
/// </summary>
public sealed class NotificationSignal : IDisposable
{
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private bool _disposed;

    /// <summary>Signals the waiter; coalesces multiple raises into a single pending wakeup.</summary>
    public void Raise()
    {
        lock (_lock)
        {
            if (!_disposed && _signal.CurrentCount == 0)
            {
                _signal.Release();
            }
        }
    }

    /// <summary>
    /// Waits until <see cref="Raise"/> is called or <paramref name="timeout"/> elapses, cancelling the losing
    /// waiter immediately so neither timers nor cancellation registrations leak across idle rounds.
    /// </summary>
    public async Task WaitAsync(TimeSpan timeout, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        if (_signal.Wait(0))
        {
            return;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delayTask = Task.Delay(timeout, timeProvider, cts.Token);
        var signalTask = _signal.WaitAsync(cts.Token);

        await Task.WhenAny(delayTask, signalTask);
        await cts.CancelAsync();

        cancellationToken.ThrowIfCancellationRequested();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (!_disposed)
            {
                _disposed = true;
                _signal.Dispose();
            }
        }
    }
}
