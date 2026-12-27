using CanliSkor.Core.Security;

namespace CanliSkor.Core.Tests.Security;

public class OpaqueTokenTests
{
    [Fact]
    public void Every_token_is_new_long_and_safe_in_a_header()
    {
        var tokens = Enumerable.Range(0, 1000).Select(_ => OpaqueToken.Create()).ToList();

        Assert.Equal(1000, tokens.Distinct().Count());
        Assert.All(tokens, token => Assert.Matches("^[A-Za-z0-9_-]{43}$", token));
    }

    [Fact]
    public void Only_the_token_itself_matches_its_hash()
    {
        var token = OpaqueToken.Create();
        var hash = OpaqueToken.Hash(token);

        Assert.True(OpaqueToken.Matches(token, hash));
        Assert.False(OpaqueToken.Matches(token[..^1], hash));
        Assert.False(OpaqueToken.Matches(hash, hash));
        Assert.False(OpaqueToken.Matches("", hash));
        Assert.False(OpaqueToken.Matches(null, hash));
        Assert.False(OpaqueToken.Matches(token, null));
        Assert.False(OpaqueToken.Matches(new string('a', 100_000), hash));
    }
}
