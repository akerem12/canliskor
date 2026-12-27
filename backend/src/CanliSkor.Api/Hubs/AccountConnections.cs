namespace CanliSkor.Api.Hubs;

/// <summary>
/// Which of the live connections belong to somebody who is signed in. The hub itself knows nobody: it is the same for
/// everyone and gets neither cookie nor token. A page that is signed in tells the account's own endpoint which connection
/// is its (<c>POST /api/me/live</c>), so only a good session can put a connection here, and only under its own account.
/// </summary>
public sealed class AccountConnections
{
    private readonly Lock _lock = new();

    /// <summary>Every open connection; null for a visitor's.</summary>
    private readonly Dictionary<string, Owner?> _open = new(StringComparer.Ordinal);

    public void Opened(string connectionId)
    {
        lock (_lock)
        {
            _open[connectionId] = null;
        }
    }

    public void Closed(string connectionId)
    {
        lock (_lock)
        {
            _open.Remove(connectionId);
        }
    }

    /// <returns>False if there is no such connection (any more).</returns>
    public bool Follow(string connectionId, Guid userId, Guid deviceId)
    {
        lock (_lock)
        {
            if (!_open.ContainsKey(connectionId))
            {
                return false;
            }

            _open[connectionId] = new Owner(userId, deviceId);
            return true;
        }
    }

    public IReadOnlyList<string> Of(Guid userId)
    {
        lock (_lock)
        {
            return [.. _open.Where(open => open.Value?.UserId == userId).Select(open => open.Key)];
        }
    }

    /// <summary>The device goes by another id from now on.</summary>
    public void Rename(Guid userId, Guid deviceId, Guid newDeviceId) =>
        Replace(owner => owner == new Owner(userId, deviceId), new Owner(userId, newDeviceId));

    /// <summary>Signed out on this device: its connections are a visitor's again.</summary>
    /// <returns>The connections it was.</returns>
    public IReadOnlyList<string> End(Guid userId, Guid deviceId) => Replace(owner => owner == new Owner(userId, deviceId), null);

    public IReadOnlyList<string> EndAll(Guid userId, Guid? exceptDeviceId) =>
        Replace(owner => owner.UserId == userId && owner.DeviceId != exceptDeviceId, null);

    private List<string> Replace(Func<Owner, bool> which, Owner? by)
    {
        lock (_lock)
        {
            List<string> found = [.. _open.Where(open => open.Value is { } owner && which(owner)).Select(open => open.Key)];
            found.ForEach(connectionId => _open[connectionId] = by);
            return found;
        }
    }

    private sealed record Owner(Guid UserId, Guid DeviceId);
}
