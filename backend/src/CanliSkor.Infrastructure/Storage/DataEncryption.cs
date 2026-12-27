using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace CanliSkor.Infrastructure.Storage;

public sealed class EncryptionOptions
{
    public const string SectionName = "Encryption";

    /// <summary>
    /// Any long random text (<c>Encryption__Key</c>). What is encrypted can only be read with the same one, so it has
    /// to stay the same from one deploy to the next.
    /// </summary>
    public string? Key { get; set; }

    /// <summary>
    /// The one from before, while changing it (<c>Encryption__PreviousKeys__0</c>): what is still encrypted with it is
    /// read and written anew at the next start.
    /// </summary>
    public List<string> PreviousKeys { get; set; } = [];
}

/// <summary>
/// AES-256-GCM for single values, so that a copy of the database is no list of addresses to send to. A value names
/// the key it was made with: <c>v1.key.data</c>. It is also bound to the row it belongs to; put into another one it
/// can't be read.
/// </summary>
internal sealed class DataEncryption : IDisposable
{
    /// <summary>Shorter could be guessed.</summary>
    public const int MinKeyLength = 32;

    private const string Version = "v1";
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    private readonly string _current;
    private readonly Dictionary<string, AesGcm> _keys = new(StringComparer.Ordinal);

    /// <exception cref="FormatException">A key is too short. The message doesn't repeat it.</exception>
    public DataEncryption(EncryptionOptions options)
    {
        string? current = null;
        foreach (var secret in (string[])[options.Key ?? "", .. options.PreviousKeys])
        {
            if (secret.Trim().Length < MinKeyLength)
            {
                throw new FormatException($"Encryption__Key needs at least {MinKeyLength} characters of random text.");
            }

            var bytes = Encoding.UTF8.GetBytes(secret.Trim());
            var name = Convert.ToHexStringLower(HKDF.DeriveKey(HashAlgorithmName.SHA256, bytes, 4, info: "canliskor key name"u8.ToArray()));
            current ??= name;
            _keys.TryAdd(name, new AesGcm(HKDF.DeriveKey(HashAlgorithmName.SHA256, bytes, 32, info: "canliskor data v1"u8.ToArray()), TagBytes));
        }

        _current = current!;
    }

    /// <param name="context">What the value is and whose; the same is needed to read it.</param>
    public string Encrypt(string value, string context)
    {
        var plain = Encoding.UTF8.GetBytes(value);
        var data = new byte[NonceBytes + TagBytes + plain.Length];
        RandomNumberGenerator.Fill(data.AsSpan(0, NonceBytes));
        _keys[_current].Encrypt(
            data.AsSpan(0, NonceBytes), plain, data.AsSpan(NonceBytes + TagBytes), data.AsSpan(NonceBytes, TagBytes), Encoding.UTF8.GetBytes(context));
        return $"{Version}.{_current}.{Base64Url.EncodeToString(data)}";
    }

    /// <returns>Null if none of the keys fits, or the value was changed or moved.</returns>
    public string? Decrypt(string encrypted, string context)
    {
        if (encrypted.Split('.') is not [Version, var name, var text] || !_keys.TryGetValue(name, out var key) || !Base64Url.IsValid(text))
        {
            return null;
        }

        var data = Base64Url.DecodeFromChars(text);
        if (data.Length < NonceBytes + TagBytes)
        {
            return null;
        }

        var plain = new byte[data.Length - NonceBytes - TagBytes];
        try
        {
            key.Decrypt(data.AsSpan(0, NonceBytes), data.AsSpan(NonceBytes + TagBytes), data.AsSpan(NonceBytes, TagBytes), plain, Encoding.UTF8.GetBytes(context));
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>False for a value made with a key from before: to be written anew.</summary>
    public bool IsCurrent(string encrypted) => encrypted.StartsWith($"{Version}.{_current}.", StringComparison.Ordinal);

    public void Dispose()
    {
        foreach (var key in _keys.Values)
        {
            key.Dispose();
        }
    }
}
