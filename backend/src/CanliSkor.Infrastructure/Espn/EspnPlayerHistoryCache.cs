using CanliSkor.Core.Caching;
using CanliSkor.Core.Domain;

namespace CanliSkor.Infrastructure.Espn;

/// <summary>
/// Players' earlier seasons. They cost up to eleven requests a player and don't change any more, while the rest of the
/// profile is renewed twice an hour. Singleton, as the provider itself is made anew for every use.
/// </summary>
internal sealed class EspnPlayerHistoryCache(TimeProvider timeProvider)
{
    /// <summary>A handful of numbers a player: well under a megabyte in all.</summary>
    private const int MaxPlayers = 1_000;

    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(2);

    private readonly ExpiringMap<string, IReadOnlyList<PlayerSeasonHistory>> _players = new(MaxPlayers, timeProvider);

    /// <returns>Null if it has to be loaded; an empty list if there is known to be nothing.</returns>
    public IReadOnlyList<PlayerSeasonHistory>? Get(string playerId) => _players.TryGet(playerId, out var history) ? history : null;

    public void Set(string playerId, IReadOnlyList<PlayerSeasonHistory> history) => _players.Set(playerId, history, KeepFor);
}
