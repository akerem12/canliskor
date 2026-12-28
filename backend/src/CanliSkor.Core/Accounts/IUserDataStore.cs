using CanliSkor.Core.Notifications;

namespace CanliSkor.Core.Accounts;

/// <summary>What an account's owner has chosen. Every method takes whose it is, and touches nobody else's.</summary>
/// <remarks>Every method throws <see cref="AccountStorageException"/> if the database can't be used.</remarks>
public interface IUserDataStore
{
    /// <param name="kickedOffSince">Matches from before this are over and left out.</param>
    Task<UserData> LoadAsync(Guid userId, DateTimeOffset kickedOffSince, CancellationToken cancellationToken = default);

    /// <returns>Null if they have changed since <see cref="PreferenceChange.Version"/>.</returns>
    Task<UserPreferences?> ChangePreferencesAsync(Guid userId, PreferenceChange change, CancellationToken cancellationToken = default);

    /// <summary>Adds the team; one that is there already stays, under the league given now.</summary>
    /// <returns>False if the account has <paramref name="max"/> already.</returns>
    Task<bool> AddTeamAsync(Guid userId, string teamId, string leagueCode, int max, CancellationToken cancellationToken = default);

    Task RemoveTeamAsync(Guid userId, string teamId, CancellationToken cancellationToken = default);

    /// <summary>Adds the player, or changes what to be told about one that is there already.</summary>
    /// <returns>False if the account has <paramref name="max"/> already.</returns>
    Task<bool> SetPlayerAsync(Guid userId, FavoritePlayer player, int max, CancellationToken cancellationToken = default);

    Task RemovePlayerAsync(Guid userId, string playerId, CancellationToken cancellationToken = default);

    /// <returns>False if the account has <paramref name="max"/> already.</returns>
    Task<bool> AddLeagueAsync(Guid userId, string leagueCode, int max, CancellationToken cancellationToken = default);

    Task RemoveLeagueAsync(Guid userId, string leagueCode, CancellationToken cancellationToken = default);

    /// <returns>False if the account has <paramref name="max"/> already.</returns>
    Task<bool> SetMatchAsync(Guid userId, MatchPreference preference, int max, CancellationToken cancellationToken = default);

    Task RemoveMatchAsync(Guid userId, string matchId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds what a browser had to what the account has, all of it or nothing. What the account has stays: its
    /// preferences win, and a match muted on either side is muted.
    /// </summary>
    /// <param name="rejected">What was refused before; kept with the result, so a repeated request gets the same answer.</param>
    /// <returns>
    /// The result of the first time, if <paramref name="importId"/> was used before; null if it was used for something else.
    /// </returns>
    Task<ImportResult?> ImportAsync(
        Guid userId, Guid importId, string payloadHash, UserData data, IReadOnlyList<RejectedEntry> rejected, AccountOptions limits,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ImportInfo>> ImportsAsync(Guid userId, CancellationToken cancellationToken = default);
}

public sealed record UserData(
    UserPreferences Preferences, IReadOnlyList<FavoriteTeam> Teams, IReadOnlyList<string> Leagues, IReadOnlyList<MatchPreference> Matches,
    IReadOnlyList<FavoritePlayer> Players);

/// <summary>Null is "never chosen", not the default: the page may then go by the browser.</summary>
/// <param name="Version">Goes up with every change; 0 if nothing was ever chosen.</param>
public sealed record UserPreferences(string? Language, string? Theme, bool? ShowOdds, int Version);

/// <summary>Null leaves a preference as it is.</summary>
/// <param name="Version">What the change is based on; null to change whatever is there.</param>
public sealed record PreferenceChange(string? Language, string? Theme, bool? ShowOdds, int? Version);

public sealed record FavoriteTeam(string TeamId, string LeagueCode);

/// <param name="PlayerId">The data source's id for the person: the same one after a transfer.</param>
/// <param name="LeagueCode">Where to look the player up; not where the player has to stay.</param>
/// <param name="Alerts">What to be told about.</param>
/// <param name="Muted">Nothing for now. What was chosen stays for later.</param>
public sealed record FavoritePlayer(string PlayerId, string LeagueCode, PlayerAlerts Alerts, bool Muted);

/// <param name="Kind"><see cref="Watch"/> or <see cref="Mute"/>.</param>
public sealed record MatchPreference(string MatchId, string LeagueCode, DateTimeOffset Kickoff, string Kind)
{
    /// <summary>Picked with the bell.</summary>
    public const string Watch = "watch";

    /// <summary>A favourite team's match that stays silent.</summary>
    public const string Mute = "mute";
}

/// <param name="Rejected">Everything that was sent and is not in the account now, each with its reason.</param>
public sealed record ImportResult(ImportCounts Added, IReadOnlyList<RejectedEntry> Rejected);

/// <summary>How many were new to the account.</summary>
/// <param name="Players">Not in results kept from before players could be followed.</param>
public sealed record ImportCounts(int Teams, int Leagues, int Matches, int Players = 0);

/// <param name="Kind">"team", "league", "match" or "player".</param>
/// <param name="Reason">Such as "unknown_league" or "match_over"; "too_many" if the account is full.</param>
public sealed record RejectedEntry(string Kind, string Id, string Reason);

public sealed record ImportInfo(Guid Id, DateTimeOffset CompletedAt);
