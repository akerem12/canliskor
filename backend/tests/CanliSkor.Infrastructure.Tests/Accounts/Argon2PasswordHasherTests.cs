using CanliSkor.Core.Accounts;
using CanliSkor.Infrastructure.Accounts;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CanliSkor.Infrastructure.Tests.Accounts;

public class Argon2PasswordHasherTests
{
    private static readonly Account Ada = new() { Email = "ada@example.org" };

    [Fact]
    public void The_hash_names_its_settings_and_has_a_salt_of_its_own()
    {
        var hasher = Hasher();

        var (one, two) = (hasher.HashPassword(Ada, "correct horse"), hasher.HashPassword(Ada, "correct horse"));

        Assert.Matches(@"^\$argon2id\$v=19\$m=19456,t=2,p=1\$[A-Za-z0-9+/]{22}\$[A-Za-z0-9+/]{43}$", one);
        Assert.NotEqual(one, two);
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(Ada, one, "correct horse"));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(Ada, one, "correct horsf"));
    }

    [Fact]
    public void Signs_beyond_ascii_and_long_passwords_count_to_the_last_one()
    {
        var hasher = Hasher();
        var password = new string('ş', 127) + "ğ";
        var hash = hasher.HashPassword(Ada, password);

        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(Ada, hash, password));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(Ada, hash, new string('ş', 128)));
    }

    [Fact]
    public void A_hash_with_weaker_settings_works_and_asks_to_be_renewed()
    {
        var hash = Hasher().HashPassword(Ada, "correct horse");

        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded, Hasher(iterations: 3).VerifyHashedPassword(Ada, hash, "correct horse"));
        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded, Hasher(memory: 32768).VerifyHashedPassword(Ada, hash, "correct horse"));
        Assert.Equal(PasswordVerificationResult.Failed, Hasher(iterations: 3).VerifyHashedPassword(Ada, hash, "wrong horse"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("correct horse")]
    [InlineData("$argon2id$v=19$m=19456,t=2,p=1$c2FsdA$aGFzaA")]
    [InlineData("$argon2id$v=19$m=99999999,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("$argon2id$v=19$m=19456,t=999,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("$argon2i$v=19$m=19456,t=2,p=1$AAAAAAAAAAAAAAAAAAAAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void A_damaged_hash_is_simply_wrong(string hash) =>
        Assert.Equal(PasswordVerificationResult.Failed, Hasher().VerifyHashedPassword(Ada, hash, "correct horse"));

    private static Argon2PasswordHasher Hasher(int memory = 19456, int iterations = 2) =>
        new(new Fixed(new AccountOptions { PasswordMemoryKiB = memory, PasswordIterations = iterations }));

    private sealed class Fixed(AccountOptions value) : IOptionsMonitor<AccountOptions>
    {
        public AccountOptions CurrentValue => value;

        public AccountOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<AccountOptions, string?> listener) => null;
    }
}
