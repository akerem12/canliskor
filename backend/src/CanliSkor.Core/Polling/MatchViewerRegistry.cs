namespace CanliSkor.Core.Polling;

/// <summary>
/// Which matches have someone looking at their page right now, by connection. The poller refreshes the details
/// of exactly these matches while they are in play, so details nobody is watching cost no provider calls.
/// Thread-safe: connections come and go on request threads while the poller reads.
/// </summary>
public sealed class MatchViewerRegistry
{
    /// <summary>Upper bound per connection, so one client can't make the poller refresh every live match.</summary>
    public const int MaxMatchesPerConnection = 4;

    /// <summary>
    /// What hasn't changed is sent again after this long: it has the time of the last look, and a page that missed something
    /// is right again.
    /// </summary>
    public static readonly TimeSpan RepeatAfter = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, HashSet<(string LeagueCode, string MatchId)>> _byConnection = new();
    private readonly Dictionary<(string LeagueCode, string MatchId), (DateTimeOffset FetchedAtUtc, string Content)> _told = new();

    /// <returns>False if the connection already watches <see cref="MaxMatchesPerConnection"/> other matches.</returns>
    public bool Watch(string connectionId, string leagueCode, string matchId)
    {
        lock (_lock)
        {
            if (!_byConnection.TryGetValue(connectionId, out var matches))
            {
                _byConnection[connectionId] = matches = [];
            }

            if (matches.Contains((leagueCode, matchId)))
            {
                return true;
            }

            if (matches.Count >= MaxMatchesPerConnection)
            {
                return false;
            }

            matches.Add((leagueCode, matchId));
            return true;
        }
    }

    public void Unwatch(string connectionId, string leagueCode, string matchId)
    {
        lock (_lock)
        {
            if (_byConnection.TryGetValue(connectionId, out var matches) && matches.Remove((leagueCode, matchId)) && matches.Count == 0)
            {
                _byConnection.Remove(connectionId);
            }
        }
    }

    /// <summary>The connection is gone: it no longer watches anything.</summary>
    public void Disconnect(string connectionId)
    {
        lock (_lock)
        {
            _byConnection.Remove(connectionId);
        }
    }

    /// <summary>Every match with at least one viewer, each once.</summary>
    public IReadOnlyList<(string LeagueCode, string MatchId)> Watched()
    {
        lock (_lock)
        {
            var watched = _byConnection.Values.SelectMany(matches => matches).ToHashSet();
            foreach (var match in _told.Keys.Where(match => !watched.Contains(match)).ToList())
            {
                _told.Remove(match);
            }

            return watched.ToList();
        }
    }

    /// <summary>
    /// Whether the open pages of a match have yet to be sent the detail fetched then; from now on they have been. It
    /// doesn't matter who had it loaded: the poller, the notifications or somebody who opened the page just now. A detail
    /// is some 40 KB for each of them, every five seconds of a match, so one that says the same as the last is left out.
    /// The same one again is news if statistics or ratings have been added to it since.
    /// </summary>
    /// <param name="content">Something short that is the same exactly if the detail is.</param>
    public bool IsNews(string leagueCode, string matchId, DateTimeOffset fetchedAtUtc, string content)
    {
        lock (_lock)
        {
            if (_told.TryGetValue((leagueCode, matchId), out var last)
                && last.Content == content
                && fetchedAtUtc - last.FetchedAtUtc < RepeatAfter)
            {
                return false;
            }

            _told[(leagueCode, matchId)] = (fetchedAtUtc, content);
            return true;
        }
    }
}
