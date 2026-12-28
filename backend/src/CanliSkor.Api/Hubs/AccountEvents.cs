using CanliSkor.Core.Accounts;
using CanliSkor.Core.Notifications;
using Microsoft.AspNetCore.SignalR;

namespace CanliSkor.Api.Hubs;

/// <summary>
/// What follows from a change to an account beyond its own tables: the notifications of all its devices, and its pages
/// that are open elsewhere. Both are in this process' memory, which is why there is one process only.
/// </summary>
internal sealed partial class AccountEvents(
    IUserDataStore store,
    PushSubscriberRegistry push,
    AccountConnections connections,
    IHubContext<LiveScoresHub, ILiveScoresClient> hub,
    ILogger<AccountEvents> logger) : ISignOutListener
{
    /// <summary>The stored subscriptions arrive moments after a start.</summary>
    private static readonly TimeSpan LoadPatience = TimeSpan.FromSeconds(8);

    /// <summary>Favourites, matches or preferences are different now.</summary>
    /// <param name="madeOn">The connection of the page that made the change: it knows.</param>
    public async Task ChangedAsync(Guid userId, string? madeOn)
    {
        try
        {
            await RefreshWishesAsync(userId);
        }
        catch (AccountStorageException ex)
        {
            // The change itself is saved. The devices hear of it with the next one, their next visit or the next start.
            LogNotRefreshed(ex.Message);
        }

        await TellAsync([.. connections.Of(userId).Where(id => id != madeOn)]);
    }

    /// <summary>Has all of the account's devices notified about what it wants now.</summary>
    public async Task RefreshWishesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await push.WaitUntilLoadedAsync(LoadPatience, cancellationToken);
        if (!push.HasDevicesOf(userId))
        {
            return;
        }

        var turn = push.NextTurn();
        var own = await store.LoadAsync(userId, DateTimeOffset.MinValue, cancellationToken);
        push.SetWishes(
            userId,
            new AccountWishes(
                own.Teams.Select(team => team.TeamId).ToHashSet(),
                own.Matches.Where(match => match.Kind == MatchPreference.Watch).Select(match => match.MatchId).ToHashSet(),
                own.Matches.Where(match => match.Kind == MatchPreference.Mute).Select(match => match.MatchId).ToHashSet(),
                own.Preferences.Language,
                own.Players.Where(player => player is { Muted: false, Alerts: not PlayerAlerts.None }).ToDictionary(player => player.PlayerId, player => player.Alerts)),
            turn);
    }

    public async Task SignedOutAsync(Guid userId, Guid deviceId)
    {
        await push.WaitUntilLoadedAsync(LoadPatience);
        await push.ForgetDeviceAsync(userId, deviceId);
        await TellAsync(connections.End(userId, deviceId));
    }

    public async Task SignedOutEverywhereAsync(Guid userId, Guid? exceptDeviceId)
    {
        await push.WaitUntilLoadedAsync(LoadPatience);
        await push.ForgetAccountAsync(userId, exceptDeviceId);
        await TellAsync(connections.EndAll(userId, exceptDeviceId));
    }

    /// <summary>Only that there is something new. The page asks for it itself, and learns that way if it is signed out.</summary>
    private Task TellAsync(IReadOnlyList<string> connectionIds) =>
        connectionIds.Count == 0 ? Task.CompletedTask : hub.Clients.Clients(connectionIds).AccountChanged();

    [LoggerMessage(Level = LogLevel.Warning, Message = "An account changed, but its devices are still notified about what it wanted before: {Problem}")]
    private partial void LogNotRefreshed(string problem);
}
