using CanliSkor.Api.Contracts;

namespace CanliSkor.Api.Hubs;

/// <summary>Messages the server sends to clients. Strongly typed, so method names can't drift from the contract.</summary>
public interface ILiveScoresClient
{
    Task MatchUpdated(MatchUpdatedMessage message);

    /// <summary>
    /// A league's matches of a day are others than before (one was added, called off, moved), or are known for the first
    /// time after the server started. The page loads the day again.
    /// </summary>
    Task MatchListChanged(MatchListChangedMessage message);

    /// <summary>The full, current detail of a match the client has open. Same shape as the REST detail.</summary>
    Task MatchDetailUpdated(MatchDetailResponse detail);

    /// <summary>
    /// The account this page is signed in to has changed on another page or device, or was signed out from there. Says
    /// no more than that; see <see cref="AccountConnections"/> for who gets it.
    /// </summary>
    Task AccountChanged();
}
