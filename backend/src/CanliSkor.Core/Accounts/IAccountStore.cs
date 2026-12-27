namespace CanliSkor.Core.Accounts;

/// <summary>
/// Sessions, devices and mailed links. The accounts themselves go through Identity's <c>IUserStore</c>.
/// Whatever is about one account takes its id, and the id is part of every statement.
/// </summary>
/// <remarks>Every method throws <see cref="AccountStorageException"/> if the database can't be used.</remarks>
public interface IAccountStore
{
    /// <summary>The session with this token, if it is still good.</summary>
    Task<AccountSession?> FindSessionAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <param name="deviceId">The device that is signing in again; null makes a new one.</param>
    /// <returns>The session's id.</returns>
    Task<Guid> AddSessionAsync(NewSession session, Guid? deviceId = null, CancellationToken cancellationToken = default);

    Task TouchSessionAsync(Guid sessionId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends the session with this token, whoever's it is: holding the token is what allows it. The device is no longer
    /// notified either.
    /// </summary>
    /// <returns>Null if there was nothing to end.</returns>
    Task<EndedSession?> EndSessionAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>The same for one of the account's sessions.</summary>
    /// <returns>Null if the account has no such session.</returns>
    Task<EndedSession?> EndSessionAsync(Guid userId, Guid sessionId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>None of the account's devices is notified any more, but for <paramref name="exceptDeviceId"/>.</summary>
    Task StopNotificationsAsync(Guid userId, Guid? exceptDeviceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes the browser or phone that is notified (<paramref name="deviceId"/>) and the one the session was started on
    /// one and the same, so that signing out ends both. Whether it really is the same has to be proven before.
    /// </summary>
    /// <returns>False if the session is over, or the device isn't there or somebody else's.</returns>
    Task<bool> UseDeviceAsync(Guid sessionId, Guid deviceId, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SessionInfo>> SessionsAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DeviceInfo>> DevicesAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Removes the device with its sessions and its notifications.</summary>
    /// <returns>False if the account has no such device.</returns>
    Task<bool> RemoveDeviceAsync(Guid userId, Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>How many links were made since then, for everybody.</summary>
    Task<int> CountLinksAsync(DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>
    /// Notes a link for the account with this address, if there is one, the link makes sense for it and it hasn't had
    /// too many, also when several ask at once. The same statements either way, so the time it takes doesn't tell whether
    /// there is an account.
    /// </summary>
    /// <returns>The address to send it to; null if none is to be sent.</returns>
    Task<string?> AddLinkAsync(NewLink link, CancellationToken cancellationToken = default);

    /// <summary>Lets a link that was just made count for the account as it is now.</summary>
    Task RestampLinkAsync(string tokenHash, string securityStamp, CancellationToken cancellationToken = default);

    /// <returns>Whose link it is; null if it is used, expired, void or never existed.</returns>
    Task<Guid?> FindLinkAsync(string tokenHash, LinkPurpose purpose, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task MarkLinkUsedAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Deletes the account and everything that belongs to it.</summary>
    Task DeleteAccountAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Deletes what is past its time, at most <paramref name="batch"/> rows of a kind at once.</summary>
    /// <returns>How many rows went; 0 when nothing is left to do.</returns>
    Task<int> CleanUpAsync(CleanUpLimits limits, int batch, CancellationToken cancellationToken = default);
}

/// <summary>The database can't be used right now, or isn't migrated. The message is safe to log.</summary>
public sealed class AccountStorageException(string message) : Exception(message);

public enum LinkPurpose
{
    VerifyEmail,
    ResetPassword,
}

/// <param name="Cooldown">No link of this kind for the account younger than this.</param>
public sealed record NewLink(
    string NormalizedEmail, LinkPurpose Purpose, string TokenHash, DateTimeOffset Now, DateTimeOffset ExpiresAt, TimeSpan Cooldown, int PerDay);

/// <param name="DeviceName">Such as "iPhone · Safari".</param>
/// <param name="MaxSessions">With this one; the oldest beyond that end.</param>
public sealed record NewSession(
    Guid UserId,
    string SecurityStamp,
    string TokenHash,
    string CsrfToken,
    bool Remembered,
    DateTimeOffset Now,
    DateTimeOffset ExpiresAt,
    string Platform,
    string? DeviceName,
    int MaxSessions);

/// <summary>A session that is good, and whose it is.</summary>
public sealed record AccountSession(
    Guid Id, Guid UserId, Guid DeviceId, string Email, DateTimeOffset AccountCreatedAt, string CsrfToken, bool Remembered,
    DateTimeOffset LastSeenAt, DateTimeOffset ExpiresAt);

public sealed record EndedSession(Guid UserId, Guid DeviceId);

public sealed record SessionInfo(
    Guid Id, Guid DeviceId, string Platform, string? DeviceName, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, DateTimeOffset ExpiresAt);

public sealed record DeviceInfo(Guid Id, string Platform, string? Name, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, int Sessions, bool HasNotifications);

/// <summary>What is older than these goes.</summary>
public sealed record CleanUpLimits(DateTimeOffset Now, DateTimeOffset EndedBefore, DateTimeOffset UnverifiedBefore, DateTimeOffset KickedOffBefore);
