using System.Diagnostics.CodeAnalysis;

namespace CanliSkor.Core.Caching;

/// <summary>
/// A dictionary that can't grow for good: every entry has an end, and there is room for so many. For what is
/// remembered for a while under keys that come from outside, where a plain dictionary would slowly fill the memory.
/// Thread-safe.
/// </summary>
/// <param name="capacity">When it is full, the entry that would end first makes room.</param>
public sealed class ExpiringMap<TKey, TValue>(int capacity, TimeProvider timeProvider)
    where TKey : notnull
{
    private readonly Lock _lock = new();
    private readonly Dictionary<TKey, (TValue Value, DateTimeOffset EndsAt)> _entries = [];

    /// <summary>Those past their end but not yet cleared away included.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                if (entry.EndsAt > timeProvider.GetUtcNow())
                {
                    value = entry.Value;
                    return true;
                }

                _entries.Remove(key);
            }
        }

        value = default;
        return false;
    }

    public void Set(TKey key, TValue value, TimeSpan keepFor)
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            if (_entries.Count >= capacity && !_entries.ContainsKey(key))
            {
                MakeRoom(now);
            }

            _entries[key] = (value, now + keepFor);
        }
    }

    public void Remove(TKey key)
    {
        lock (_lock)
        {
            _entries.Remove(key);
        }
    }

    // Only when it is full, so ordinary use costs nothing extra.
    private void MakeRoom(DateTimeOffset now)
    {
        foreach (var over in _entries.Where(entry => entry.Value.EndsAt <= now).Select(entry => entry.Key).ToList())
        {
            _entries.Remove(over);
        }

        if (_entries.Count >= capacity)
        {
            _entries.Remove(_entries.MinBy(entry => entry.Value.EndsAt).Key);
        }
    }
}
