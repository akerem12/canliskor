using System.Collections.Concurrent;
using CanliSkor.Core.Abstractions;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// The browsers to notify. The notifier reads them from memory; every change is also written to the store, and
/// after a restart <see cref="LoadAsync"/> brings them back, so nobody has to open the site again to stay subscribed.
/// </summary>
public sealed class PushSubscriberRegistry(IPushSubscriberStore store)
{
    /// <summary>A bound on memory, far above what the site sees; beyond it new browsers are turned away.</summary>
    public const int MaxSubscribers = 10_000;

    private readonly ConcurrentDictionary<string, Entry> _subscribers = new();
    // Tracks endpoints removed before or during startup LoadAsync so an in-flight DB read cannot resurrect them.
    private readonly ConcurrentDictionary<string, byte> _removedBeforeLoad = new();
    private volatile bool _loaded;

    /// <summary>
    /// Adds the subscriber, or replaces what was known about it. The same device at another address (it subscribed
    /// anew) replaces its old self, so it isn't told everything twice.
    /// </summary>
    /// <returns>False if the registry is full and the subscriber is new.</returns>
    public async Task<bool> RegisterAsync(PushSubscriber subscriber, CancellationToken cancellationToken = default)
    {
        var known = _subscribers.GetValueOrDefault(subscriber.Endpoint);

        // Fast path for the 10-minute browser heartbeat: if nothing changed and it is stored, skip scanning and DB writes.
        if (known is { Stored: true } && known.Subscriber.SameAs(subscriber))
        {
            return true;
        }

        var oldSelves = subscriber.DeviceId is null
            ? []
            : _subscribers.Values
                .Where(e => e.Subscriber.DeviceId == subscriber.DeviceId && e.Subscriber.Endpoint != subscriber.Endpoint)
                .ToList();

        // A device replacing its old endpoint keeps the same slot count, so allow it even at capacity.
        if (known is null && oldSelves.Count == 0 && _subscribers.Count >= MaxSubscribers)
        {
            return false;
        }

        foreach (var old in oldSelves)
        {
            await RemoveAsync(old.Subscriber.Endpoint, cancellationToken);
        }

        _removedBeforeLoad.TryRemove(subscriber.Endpoint, out _);

        // In memory first: the subscriber is notified even if the store is down, and the browser's next
        // repeat tries the store again.
        var pending = new Entry(subscriber, Stored: false);
        _subscribers[subscriber.Endpoint] = pending;
        if (await store.SaveAsync(subscriber, cancellationToken))
        {
            _subscribers.TryUpdate(subscriber.Endpoint, pending with { Stored = true }, pending);
        }

        return true;
    }

    public async Task RemoveAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        if (!_loaded)
        {
            _removedBeforeLoad[endpoint] = 0;
        }

        _subscribers.TryRemove(endpoint, out _);
        await store.RemoveAsync(endpoint, cancellationToken);
    }

    public IReadOnlyList<PushSubscriber> All() => [.. _subscribers.Values.Select(entry => entry.Subscriber)];

    /// <summary>Brings back the stored subscribers. Whoever registered or unsubscribed in the meantime wins.</summary>
    /// <returns>How many were stored; null if the store couldn't be read.</returns>
    public async Task<int?> LoadAsync(CancellationToken cancellationToken = default)
    {
        var stored = await store.LoadAllAsync(cancellationToken);
        if (stored is null)
        {
            return null;
        }

        foreach (var subscriber in stored)
        {
            if (_removedBeforeLoad.ContainsKey(subscriber.Endpoint))
            {
                continue;
            }

            _subscribers.TryAdd(subscriber.Endpoint, new Entry(subscriber, Stored: true));
        }

        _loaded = true;
        _removedBeforeLoad.Clear();
        return stored.Count;
    }

    /// <param name="Stored">The store has exactly this; false after a failed write.</param>
    private sealed record Entry(PushSubscriber Subscriber, bool Stored);
}
