namespace CanliSkor.Core.Accounts;

/// <summary>
/// Told when somebody ends a session: signing out, removing a device, a new password, deleting the account. What hangs
/// on the session ends with it: the device's notifications about the account's teams, and its live connection.
/// <para>
/// A session that merely ran out isn't reported. Nobody asked for silence then, and somebody who opens the site once a
/// month would stop hearing from it without knowing why.
/// </para>
/// </summary>
public interface ISignOutListener
{
    Task SignedOutAsync(Guid userId, Guid deviceId);

    /// <param name="exceptDeviceId">The one device that stays signed in, if any.</param>
    Task SignedOutEverywhereAsync(Guid userId, Guid? exceptDeviceId);
}
