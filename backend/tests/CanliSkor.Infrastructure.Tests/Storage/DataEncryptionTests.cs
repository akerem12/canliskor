using CanliSkor.Infrastructure.Storage;

namespace CanliSkor.Infrastructure.Tests.Storage;

public class DataEncryptionTests
{
    private const string Key = "a-long-random-text-that-nobody-knows-1";
    private const string OtherKey = "another-long-random-text-nobody-knows-2";

    [Fact]
    public void What_is_encrypted_comes_back_and_never_looks_the_same_twice()
    {
        using var encryption = new DataEncryption(new EncryptionOptions { Key = Key });

        var (one, two) = (encryption.Encrypt("https://push.example/ğ", "row 1"), encryption.Encrypt("https://push.example/ğ", "row 1"));

        Assert.NotEqual(one, two);
        Assert.DoesNotContain("push", one, StringComparison.Ordinal);
        Assert.Equal("https://push.example/ğ", encryption.Decrypt(one, "row 1"));
        // The same key text after a restart is the same key.
        using var restarted = new DataEncryption(new EncryptionOptions { Key = $" {Key}\n" });
        Assert.Equal("https://push.example/ğ", restarted.Decrypt(two, "row 1"));
    }

    [Fact]
    public void Moved_changed_or_foreign_values_are_not_read()
    {
        using var encryption = new DataEncryption(new EncryptionOptions { Key = Key });
        using var other = new DataEncryption(new EncryptionOptions { Key = OtherKey });
        var value = encryption.Encrypt("secret", "row 1");

        Assert.Null(encryption.Decrypt(value, "row 2"));
        Assert.Null(other.Decrypt(value, "row 1"));
        Assert.Null(encryption.Decrypt(value[..^3] + (value[^3] == 'A' ? 'B' : 'A') + value[^2..], "row 1"));
        foreach (var nonsense in new[] { "", "v1", "v1.x.y", "secret", value[..^20], value.Replace("v1", "v2", StringComparison.Ordinal) })
        {
            Assert.Null(encryption.Decrypt(nonsense, "row 1"));
        }
    }

    [Fact]
    public void A_key_from_before_still_reads_but_does_not_write()
    {
        using var before = new DataEncryption(new EncryptionOptions { Key = OtherKey });
        using var now = new DataEncryption(new EncryptionOptions { Key = Key, PreviousKeys = [OtherKey] });
        var old = before.Encrypt("secret", "row");

        Assert.Equal("secret", now.Decrypt(old, "row"));
        Assert.False(now.IsCurrent(old));
        Assert.True(now.IsCurrent(now.Encrypt("secret", "row")));
        Assert.Null(before.Decrypt(now.Encrypt("secret", "row"), "row"));
    }

    [Theory]
    [InlineData("short", null)]
    [InlineData(Key, "short")]
    public void A_key_that_could_be_guessed_is_refused_without_repeating_it(string key, string? previous)
    {
        var refused = Assert.Throws<FormatException>(() =>
            new DataEncryption(new EncryptionOptions { Key = key, PreviousKeys = previous is null ? [] : [previous] }));

        Assert.DoesNotContain("short", refused.Message, StringComparison.Ordinal);
    }
}
