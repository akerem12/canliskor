using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// Who follows a team, a match or a player, the other way round from what is stored with each subscriber: a goal is about one
/// match, and looking through everybody for each match in play, every few seconds, is what this saves. Not
/// thread-safe; <see cref="PushSubscriberRegistry"/> changes it together with its subscribers.
/// </summary>
internal sealed class FollowerIndex
{
    private readonly Dictionary<string, HashSet<Guid>> _byTeam = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<Guid>> _byMatch = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<Guid>> _byPlayer = new(StringComparer.Ordinal);

    /// <summary>How many teams, matches and players anybody follows.</summary>
    public int Count => _byTeam.Count + _byMatch.Count + _byPlayer.Count;

    public bool HasPlayers => _byPlayer.Count > 0;

    public void Add(PushSubscriber subscriber)
    {
        Add(_byTeam, subscriber.TeamIds, subscriber.Id);
        Add(_byMatch, subscriber.MatchIds, subscriber.Id);
        Add(_byPlayer, subscriber.Players.Keys, subscriber.Id);
    }

    /// <param name="subscriber">As it was added.</param>
    public void Remove(PushSubscriber subscriber)
    {
        Remove(_byTeam, subscriber.TeamIds, subscriber.Id);
        Remove(_byMatch, subscriber.MatchIds, subscriber.Id);
        Remove(_byPlayer, subscriber.Players.Keys, subscriber.Id);
    }

    /// <summary>Everybody who picked the match or one of its teams, each once. Mutes are not looked at here.</summary>
    public IReadOnlyCollection<Guid> Of(Match match)
    {
        HashSet<Guid>? only = null;
        HashSet<Guid>? all = null;
        foreach (var some in new[]
        {
            _byMatch.GetValueOrDefault(match.Id), _byTeam.GetValueOrDefault(match.HomeTeam.Id), _byTeam.GetValueOrDefault(match.AwayTeam.Id),
        })
        {
            if (some is null)
            {
                continue;
            }

            if (only is null)
            {
                only = some;
            }
            else
            {
                (all ??= [.. only]).UnionWith(some);
            }
        }

        return all ?? only ?? [];
    }

    /// <summary>Everybody who follows the player, whatever they want to hear.</summary>
    public IReadOnlyCollection<Guid> OfPlayer(string playerId) => _byPlayer.GetValueOrDefault(playerId) ?? (IReadOnlyCollection<Guid>)[];

    private static void Add(Dictionary<string, HashSet<Guid>> index, IEnumerable<string> followed, Guid id)
    {
        foreach (var key in followed)
        {
            if (!index.TryGetValue(key, out var ids))
            {
                index[key] = ids = [];
            }

            ids.Add(id);
        }
    }

    private static void Remove(Dictionary<string, HashSet<Guid>> index, IEnumerable<string> followed, Guid id)
    {
        foreach (var key in followed)
        {
            // Nobody left: matches come and go, so an empty set must not stay behind.
            if (index.TryGetValue(key, out var ids) && ids.Remove(id) && ids.Count == 0)
            {
                index.Remove(key);
            }
        }
    }
}
