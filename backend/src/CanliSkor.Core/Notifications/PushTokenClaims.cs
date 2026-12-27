using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Security;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// Registrations of Firebase tokens nobody has proved to own yet. A token is only a name: who knows one could
/// otherwise register it, or take over the subscription behind it. So the secret goes to the phone itself
/// (<see cref="IPushTokenVerifier"/>), and nothing changes until the phone comes back with it.
/// </summary>
internal sealed class PushTokenClaims(TimeProvider timeProvider)
{
    private const int MaxPending = 1_000;

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>A phone isn't sent a second message within this time, however often its token is named.</summary>
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Pending> _byToken = [];

    /// <returns>Null while a claim made moments ago is still on its way to the phone, or if there are too many.</returns>
    public PushClaim? Open(string token, Guid id)
    {
        var now = timeProvider.GetUtcNow();
        lock (_lock)
        {
            if (_byToken.TryGetValue(token, out var pending) && now - pending.At < Cooldown)
            {
                return null;
            }

            if (_byToken.Count >= MaxPending)
            {
                foreach (var (old, _) in _byToken.Where(entry => now - entry.Value.At > Lifetime).ToList())
                {
                    _byToken.Remove(old);
                }

                if (_byToken.Count >= MaxPending)
                {
                    return null;
                }
            }

            var claim = new PushClaim(id, OpaqueToken.Create());
            _byToken[token] = new Pending(id, OpaqueToken.Hash(claim.Secret), now);
            return claim;
        }
    }

    /// <summary>Uses up the claim. True only for the token, the id and the secret that belong together.</summary>
    public bool Redeem(string token, Guid id, string? secret)
    {
        lock (_lock)
        {
            return _byToken.TryGetValue(token, out var pending)
                && pending.Id == id
                && timeProvider.GetUtcNow() - pending.At <= Lifetime
                && OpaqueToken.Matches(secret, pending.SecretHash)
                && _byToken.Remove(token);
        }
    }

    /// <summary>The message didn't get out, so the next try needn't wait.</summary>
    public void Withdraw(string token)
    {
        lock (_lock)
        {
            _byToken.Remove(token);
        }
    }

    private sealed record Pending(Guid Id, string SecretHash, DateTimeOffset At);
}
