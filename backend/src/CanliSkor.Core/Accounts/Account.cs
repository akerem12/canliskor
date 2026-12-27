using Microsoft.AspNetCore.Identity;

namespace CanliSkor.Core.Accounts;

/// <summary>
/// Somebody with an account. ASP.NET Core Identity's <see cref="UserManager{TUser}"/> works on it. An e-mail address
/// and a password are all there is: no name, no phone number, no birthday.
/// </summary>
public sealed class Account
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>As it was typed; mails go here.</summary>
    public required string Email { get; set; }

    /// <summary>In capitals: what an account is found by and what is unique.</summary>
    public string NormalizedEmail { get; set; } = "";

    /// <summary>Null for an account without a password, once there is another way to sign in.</summary>
    public string? PasswordHash { get; set; }

    /// <summary>
    /// Every session and every link that was mailed carries the stamp of its day. A new one, which comes with every
    /// new password, ends them all in the same write.
    /// </summary>
    public string SecurityStamp { get; set; } = "";

    /// <summary>Null until the owner of the address has shown that it is theirs. Until then nobody can sign in.</summary>
    public DateTimeOffset? EmailVerifiedAt { get; set; }

    /// <summary>The version that was read; a write only succeeds on that one.</summary>
    public int Version { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>What an address has to look like. Only plain ASCII: addresses that merely look like another's can't exist.</summary>
public static class EmailAddress
{
    public const int MaxLength = 254;

    public static bool IsValid(string? email)
    {
        if (email is not { Length: >= 6 and <= MaxLength } || !email.All(c => char.IsAscii(c) && c > ' ' && c != 127))
        {
            return false;
        }

        var at = email.IndexOf('@', StringComparison.Ordinal);
        var domain = email[(at + 1)..];
        return at is > 0 and <= 64
            && !email[..at].AsSpan().ContainsAny("\"(),:;<>[]\\")
            && domain.Split('.') is { Length: >= 2 } labels
            && labels.All(label => label is { Length: >= 1 and <= 63 }
                && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && label[0] != '-' && label[^1] != '-');
    }
}

/// <summary>The address is checked before anything else looks at it, so Identity's own, much looser check isn't needed.</summary>
internal sealed class AccountValidator : IUserValidator<Account>
{
    public Task<IdentityResult> ValidateAsync(UserManager<Account> manager, Account user) =>
        Task.FromResult(EmailAddress.IsValid(user.Email)
            ? IdentityResult.Success
            : IdentityResult.Failed(new IdentityError { Code = "InvalidEmail", Description = "Not an e-mail address." }));
}

/// <summary>
/// Length is what makes a password hard to guess, so that is what is asked for, not a mixture of signs. The upper
/// limit only keeps a request from making the server chew on a book.
/// </summary>
public sealed class PasswordRules : IPasswordValidator<Account>
{
    public const int MinLength = 10;
    public const int MaxLength = 128;

    private const int MinDifferent = 5;

    public Task<IdentityResult> ValidateAsync(UserManager<Account> manager, Account user, string? password) =>
        Task.FromResult(Check(password, user.Email) is { } problem
            ? IdentityResult.Failed(new IdentityError { Code = problem, Description = "The password doesn't meet the rules." })
            : IdentityResult.Success);

    /// <returns>What is wrong with it, as a code the page has words for; null if nothing is.</returns>
    public static string? Check(string? password, string? email) =>
        password is not { Length: >= MinLength } ? "password_too_short"
        : password.Length > MaxLength ? "password_too_long"
        : password.Distinct().Count() < MinDifferent || IsAddress(password, email) ? "password_too_simple"
        : null;

    private static bool IsAddress(string password, string? email) =>
        email is not null
        && (password.Equals(email, StringComparison.OrdinalIgnoreCase) || password.Equals(email.Split('@')[0], StringComparison.OrdinalIgnoreCase));
}
