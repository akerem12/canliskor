using System.Collections.Concurrent;

namespace CanliSkor.Core.Polling;

/// <summary>
/// When each league's day is due for its next poll: every few seconds while it has a match in play or about to
/// kick off, rarely otherwise. Also what is being fetched right now, as a slow answer outlives the round that asked for
/// it. Kept in memory only, and nothing depends on it surviving: after a restart every league is simply due at once.
/// </summary>
public sealed class PollSchedule
{
    /// <summary>
    /// How many leagues are fetched side by side. One after another, a goal in the last league waited for the answers of
    /// all those before it; all fourteen at once would be a burst at an unofficial API.
    /// </summary>
    public const int MaxParallelFetches = 4;

    private readonly ConcurrentDictionary<(string LeagueCode, DateOnly Date), DateTimeOffset> _dueAt = new();
    private readonly ConcurrentDictionary<string, byte> _running = new(StringComparer.Ordinal);

    /// <summary>Shared by all rounds, so the limit also holds while answers of an earlier round are still on their way.</summary>
    internal SemaphoreSlim FetchSlots { get; } = new(MaxParallelFetches, MaxParallelFetches);

    /// <returns>False if the same work, begun in an earlier round, isn't done yet. It must not be done twice at once.</returns>
    public bool TryBegin(string work) => _running.TryAdd(work, 0);

    public void End(string work) => _running.TryRemove(work, out _);

    public bool IsRunning(string work) => _running.ContainsKey(work);

    /// <summary>True for a league's day that was never polled, too.</summary>
    public bool IsDue(string leagueCode, DateOnly date, DateTimeOffset nowUtc) =>
        !_dueAt.TryGetValue((leagueCode, date), out var dueAt) || dueAt <= nowUtc;

    public void Set(string leagueCode, DateOnly date, DateTimeOffset dueAtUtc) => _dueAt[(leagueCode, date)] = dueAtUtc;

    /// <returns>Null if the league's day was never polled. A failed poll counts: it is the answer that is missing then.</returns>
    public DateTimeOffset? DueAt(string leagueCode, DateOnly date) =>
        _dueAt.TryGetValue((leagueCode, date), out var dueAt) ? dueAt : null;

    /// <summary>Drops the days nobody polls any more.</summary>
    public void ForgetBefore(DateOnly date)
    {
        foreach (var key in _dueAt.Keys.Where(k => k.Date < date))
        {
            _dueAt.TryRemove(key, out _);
        }
    }
}
