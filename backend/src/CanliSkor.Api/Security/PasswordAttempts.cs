using System.Threading.RateLimiting;

namespace CanliSkor.Api.Security;

/// <summary>
/// How often a password may be tried for one account. The limit for one visitor is strict. The one for everybody
/// together is there for guesses sent from many addresses, and is wide, so a stranger can't easily keep the owner
/// out; whoever is signed in already doesn't notice it, and a new password can always be asked for by mail.
/// <para>It counts the same for an address without an account, so it doesn't tell whether there is one.</para>
/// </summary>
public sealed class PasswordAttempts : IDisposable
{
    public const int PerVisitor = 10;
    public const int PerAccount = 50;
    private const int Buckets = 65_536;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly PartitionedRateLimiter<string> _visitors = Limiter(PerVisitor);
    private readonly PartitionedRateLimiter<string> _accounts = Limiter(PerAccount);

    /// <param name="account">The address that was typed, or the account's id.</param>
    /// <returns>True if this attempt is one too many.</returns>
    public bool IsOneTooMany(HttpContext context, string? account)
    {
        account = account is null ? "" : account.Length <= 254 ? account.Trim().ToUpperInvariant() : "";
        using var visitor = _visitors.AttemptAcquire($"{VisitorAddress.LimitKey(context)} {account}");
        if (!visitor.IsAcquired)
        {
            return true;
        }

        using var everybody = _accounts.AttemptAcquire(account);
        return !everybody.IsAcquired;
    }

    public void Dispose()
    {
        _visitors.Dispose();
        _accounts.Dispose();
    }

    // Spread over a fixed number of counters, so made-up addresses can't fill the memory.
    private static PartitionedRateLimiter<string> Limiter(int permits) => PartitionedRateLimiter.Create<string, int>(key =>
        RateLimitPartition.GetFixedWindowLimiter(
            (int)((uint)key.GetHashCode() % Buckets),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = Window, QueueLimit = 0 }));
}
