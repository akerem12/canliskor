using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CanliSkor.Core.Accounts;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using NSec.Cryptography;

namespace CanliSkor.Infrastructure.Accounts;

/// <summary>
/// Argon2id from libsodium. The hash says what it was made with, in the usual form
/// (<c>$argon2id$v=19$m=19456,t=2,p=1$salt$hash</c>), so the settings can be raised at any time: old hashes go on
/// working and are renewed when their owner signs in.
/// </summary>
internal sealed class Argon2PasswordHasher(IOptionsMonitor<AccountOptions> options) : IPasswordHasher<Account>
{
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    /// <summary>What a stored hash may ask for at most, so a damaged one can't take all the memory.</summary>
    private const int MostMemoryKiB = 262_144;
    private const int MostIterations = 20;

    private const string Prefix = "$argon2id$v=19$";

    public string HashPassword(Account user, string password)
    {
        var (memory, iterations) = (options.CurrentValue.PasswordMemoryKiB, options.CurrentValue.PasswordIterations);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Derive(password, salt, memory, iterations);
        return string.Create(CultureInfo.InvariantCulture, $"{Prefix}m={memory},t={iterations},p=1${Encode(salt)}${Encode(hash)}");
    }

    public PasswordVerificationResult VerifyHashedPassword(Account user, string hashedPassword, string providedPassword)
    {
        if (!TryRead(hashedPassword, out var memory, out var iterations, out var salt, out var hash)
            || !CryptographicOperations.FixedTimeEquals(Derive(providedPassword, salt, memory, iterations), hash))
        {
            return PasswordVerificationResult.Failed;
        }

        return memory < options.CurrentValue.PasswordMemoryKiB || iterations < options.CurrentValue.PasswordIterations
            ? PasswordVerificationResult.SuccessRehashNeeded
            : PasswordVerificationResult.Success;
    }

    private static byte[] Derive(string password, byte[] salt, int memory, int iterations)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            // The library knows one lane only, which is what one password at a time on a small server wants.
            return PasswordBasedKeyDerivationAlgorithm
                .Argon2id(new Argon2Parameters { DegreeOfParallelism = 1, MemorySize = memory, NumberOfPasses = iterations })
                .DeriveBytes(bytes, salt, HashBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static bool TryRead(string text, out int memory, out int iterations, out byte[] salt, out byte[] hash)
    {
        (memory, iterations, salt, hash) = (0, 0, [], []);
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)
            || text[Prefix.Length..].Split('$') is not [var settings, var saltText, var hashText]
            || settings.Split(',') is not [['m', '=', .. var m], ['t', '=', .. var t], "p=1"]
            || !int.TryParse(m, NumberStyles.None, CultureInfo.InvariantCulture, out memory) || memory is < 8 or > MostMemoryKiB
            || !int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out iterations) || iterations is < 1 or > MostIterations)
        {
            return false;
        }

        try
        {
            (salt, hash) = (Decode(saltText), Decode(hashText));
        }
        catch (FormatException)
        {
            return false;
        }

        return salt.Length == SaltBytes && hash.Length == HashBytes;
    }

    // The usual form has plain base64 without the padding.
    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[] Decode(string text) => Convert.FromBase64String(text + new string('=', (4 - (text.Length % 4)) % 4));
}
