using System.Collections.Concurrent;
using Microsoft.Extensions.Diagnostics.Sampling;
using Microsoft.Extensions.Logging.Abstractions;

namespace CanliSkor.Api.Logging;

/// <summary>
/// Lets a repeated warning or error into the log a few times and then leaves it out for a while. With a data source,
/// the database or a push service away, the same one would otherwise come for every league, subscriber or visitor,
/// again and again, and bury everything else.
/// </summary>
internal sealed class RepeatedLogSampler(TimeProvider timeProvider) : LoggingSampler
{
    internal const int Allowed = 5;

    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private const int MaxKinds = 1_000;

    private readonly ConcurrentDictionary<(string Category, int EventId, string? EventName, Type? Exception), Seen> _seen = new();

    public override bool ShouldSample<TState>(in LogEntry<TState> logEntry)
    {
        // A critical one is always said.
        if (logEntry.LogLevel is not (LogLevel.Warning or LogLevel.Error))
        {
            return true;
        }

        if (_seen.Count > MaxKinds)
        {
            _seen.Clear();
        }

        // Told apart by what kind of line it is, not by its text, which differs with every match and visitor.
        var seen = _seen.GetOrAdd(
            (logEntry.Category, logEntry.EventId.Id, logEntry.EventId.Name, logEntry.Exception?.GetType()), static _ => new Seen());
        lock (seen)
        {
            var now = timeProvider.GetUtcNow();
            if (now - seen.Since >= Window)
            {
                seen.Since = now;
                seen.Count = 0;
            }

            return ++seen.Count <= Allowed;
        }
    }

    private sealed class Seen
    {
        public DateTimeOffset Since { get; set; } = DateTimeOffset.MinValue;

        public int Count { get; set; }
    }
}
