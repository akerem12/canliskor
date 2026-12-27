using CanliSkor.Core.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Accounts;

/// <summary>
/// Hashing a password is slow and takes a lot of memory, on purpose. On a server with a tenth of a CPU, a handful at
/// once would stop everything else, so they take turns, and beyond a short queue the next is sent away.
/// </summary>
public sealed class PasswordWork(IPasswordHasher<Account> hasher, IOptions<AccountOptions> options) : IDisposable
{
    private static readonly Account Nobody = new() { Email = "" };

    private readonly SemaphoreSlim _turns = new(options.Value.PasswordConcurrency);
    private readonly int _room = options.Value.PasswordConcurrency + options.Value.PasswordQueue;
    private int _inside;
    private string? _nobodysHash;

    /// <exception cref="AccountsBusyException">Too many are waiting already.</exception>
    public Task<string> HashAsync(string password, CancellationToken cancellationToken = default) =>
        RunAsync(() => hasher.HashPassword(Nobody, password), cancellationToken);

    /// <summary>
    /// Compares; for an account that doesn't exist it takes just as long, so the time doesn't tell which it was.
    /// </summary>
    /// <param name="hash">Null for an account that doesn't exist or has no password: always wrong.</param>
    /// <exception cref="AccountsBusyException">Too many are waiting already.</exception>
    public Task<PasswordVerificationResult> VerifyAsync(string? hash, string password, CancellationToken cancellationToken = default) =>
        RunAsync(
            () =>
            {
                if (hash is not null)
                {
                    return hasher.VerifyHashedPassword(Nobody, hash, password);
                }

                hasher.VerifyHashedPassword(Nobody, _nobodysHash ??= hasher.HashPassword(Nobody, OpaqueToken.Create()), password);
                return PasswordVerificationResult.Failed;
            },
            cancellationToken);

    public void Dispose() => _turns.Dispose();

    private async Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _inside) > _room)
        {
            Interlocked.Decrement(ref _inside);
            throw new AccountsBusyException();
        }

        try
        {
            await _turns.WaitAsync(cancellationToken);
            try
            {
                return work();
            }
            finally
            {
                _turns.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref _inside);
        }
    }
}

/// <summary>Too many people are signing in at this moment; worth another try in a few seconds.</summary>
public sealed class AccountsBusyException() : Exception("Too many passwords are being checked at once.");
