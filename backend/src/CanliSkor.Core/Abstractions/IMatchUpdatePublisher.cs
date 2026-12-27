using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Abstractions;

/// <summary>
/// Pushes match changes to connected clients. Core only knows "publish"; the transport (SignalR) lives in the Api.
/// </summary>
public interface IMatchUpdatePublisher
{
    Task PublishAsync(IReadOnlyList<MatchChange> changes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tells clients that a league's matches of a day are others than before (<see cref="Polling.MatchChangeDetector.ListChanged"/>),
    /// or known for the first time. They load the day again.
    /// </summary>
    Task PublishListChangedAsync(string leagueCode, DateOnly date, CancellationToken cancellationToken = default);

    /// <summary>Sends a freshly loaded match detail to the clients that have that match open.</summary>
    Task PublishDetailAsync(MatchDetailSnapshot snapshot, CancellationToken cancellationToken = default);
}
