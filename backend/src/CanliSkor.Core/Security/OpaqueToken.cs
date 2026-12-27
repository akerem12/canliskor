using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace CanliSkor.Core.Security;

/// <summary>
/// A secret handed to a client, which proves with it later that something here is its own. Only the hash is kept, so
/// whoever reads the database or a log can't act as the client. A plain hash is enough: the secret is 256 random
/// bits, nothing a dictionary would find (unlike a password).
/// </summary>
public static class OpaqueToken
{
    private const int Bytes = 32;

    /// <summary>Longer than any secret of ours; anything beyond isn't worth hashing.</summary>
    private const int MaxLength = 128;

    /// <summary>A new secret, safe in a header, a URL or JSON (base64url, 43 characters).</summary>
    public static string Create() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(Bytes));

    /// <summary>False for what can't be one of ours, so nobody has to go looking for it.</summary>
    public static bool LooksLikeOne(string? token) =>
        token is { Length: 43 } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>True if <paramref name="hash"/> was made from this secret. Takes equally long however much of it is right.</summary>
    public static bool Matches(string? token, string? hash) =>
        token is { Length: > 0 and <= MaxLength }
        && hash is not null
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(token)), Encoding.ASCII.GetBytes(hash));
}
