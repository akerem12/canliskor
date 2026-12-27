using CanliSkor.Core.Accounts;

namespace CanliSkor.Core.Tests.Accounts;

public class AccountRulesTests
{
    [Theory]
    [InlineData("ada@example.org", true)]
    [InlineData("a.b+c_d@sub.example-site.co.uk", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("ada", false)]
    [InlineData("@example.org", false)]
    [InlineData("ada@example", false)]
    [InlineData("ada@@example.org", false)]
    [InlineData("ada@-example.org", false)]
    [InlineData("ada@example..org", false)]
    [InlineData("ada lovelace@example.org", false)]
    [InlineData("ada@example.org\r\nBcc: all@example.org", false)]
    [InlineData("<ada@example.org>", false)]
    [InlineData("ada@example.org,bob@example.org", false)]
    [InlineData("аda@example.org", false)] // A Cyrillic "а".
    public void An_address_is_plain_and_only_one(string? email, bool valid) => Assert.Equal(valid, EmailAddress.IsValid(email));

    [Fact]
    public void An_address_has_a_most() => Assert.False(EmailAddress.IsValid(new string('a', 60) + "@" + string.Join('.', Enumerable.Repeat(new string('b', 60), 4)) + ".org"));

    [Theory]
    [InlineData("correct horse", null)]
    [InlineData("şifrem çok uzun", null)]
    [InlineData("123456789", "password_too_short")]
    [InlineData("aaaabbbbaaaa", "password_too_simple")]
    [InlineData("Ada.Lovelace@example.org", "password_too_simple")]
    [InlineData("ada.lovelace", "password_too_simple")]
    public void A_password_has_to_be_long_and_not_the_address(string password, string? problem) =>
        Assert.Equal(problem, PasswordRules.Check(password, "ada.lovelace@example.org"));

    [Fact]
    public void A_password_has_a_most() =>
        Assert.Equal("password_too_long", PasswordRules.Check(string.Concat(Enumerable.Repeat("abcdefgh", 17)), "ada@example.org"));

    [Theory]
    [InlineData("tr", "24 saat")]
    [InlineData("en", "24 hours")]
    public void The_mail_has_the_link_behind_a_hash_and_says_how_long_it_works(string language, string lifetime)
    {
        var mail = AccountEmails.Verify("ada@example.org", "https://scores.test/", "SECRET", TimeSpan.FromHours(24), language);

        Assert.Contains("https://scores.test/?view=account&page=verify#token=SECRET", mail.Text, StringComparison.Ordinal);
        Assert.Contains("href=\"https://scores.test/?view=account&amp;page=verify#token=SECRET\"", mail.Html, StringComparison.Ordinal);
        Assert.Contains(lifetime, mail.Text, StringComparison.Ordinal);
        Assert.Contains(lifetime, mail.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_outbox_does_not_grow_without_end()
    {
        var outbox = new EmailOutbox();
        var mail = new EmailMessage("a", "b", "c", "d");

        Assert.Equal(200, Enumerable.Range(0, 250).Count(_ => outbox.Post(mail)));
    }
}
