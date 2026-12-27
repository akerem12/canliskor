using CanliSkor.Core.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CanliSkor.Core.Accounts;

/// <summary>
/// Registering, signing in and out, and everything about passwords. Identity's <see cref="UserManager{TUser}"/>
/// looks after the account itself; sessions and links are ours, because they have to outlive a restart and end the
/// moment they are told to.
/// <para>
/// Nobody who asks learns whether an address has an account: registering, asking for a link and signing in answer the
/// same either way, and take about as long. The mailbox gets to know.
/// </para>
/// </summary>
public sealed partial class AccountService(
    UserManager<Account> accounts,
    IAccountStore store,
    PasswordWork passwords,
    IEmailSender mailer,
    EmailOutbox outbox,
    IOptionsMonitor<AccountOptions> options,
    ISignOutListener listener,
    TimeProvider timeProvider,
    ILogger<AccountService> logger)
{
    /// <summary>The time of a visit is only written down when it is this much newer: a visit costs no write.</summary>
    private static readonly TimeSpan SeenStep = TimeSpan.FromHours(1);

    private AccountOptions Options => options.CurrentValue;

    /// <summary>False if no mail can be sent: then no account can be opened and no password reset.</summary>
    public bool CanMail => mailer.IsConfigured && Options.SiteUrl is not null;

    // Opening an account

    /// <returns>Null if a mail is on its way, or would be if the address were free; otherwise what is wrong.</returns>
    public async Task<AccountProblem?> RegisterAsync(string? email, string? password, string language, CancellationToken cancellationToken = default)
    {
        email = email?.Trim();
        if (!EmailAddress.IsValid(email))
        {
            return new AccountProblem("invalid_email");
        }

        if (PasswordRules.Check(password, email) is { } problem)
        {
            return new AccountProblem(problem);
        }

        if (await MailProblemAsync(cancellationToken) is { } noMail)
        {
            return noMail;
        }

        // Before looking the address up: it takes the longest, and it is always done.
        var hash = await passwords.HashAsync(password!, cancellationToken);

        var known = await accounts.FindByEmailAsync(email!);
        if (known is null)
        {
            // Two at the same time: the database takes one, and the other goes on as if it had come later.
            var created = await accounts.CreateAsync(new Account { Email = email!, PasswordHash = hash, CreatedAt = timeProvider.GetUtcNow() });
            if (created.Succeeded)
            {
                LogCreated();
            }
        }

        if (known is not { EmailVerifiedAt: not null })
        {
            var token = OpaqueToken.Create();
            if (await AddLinkAsync(email!, LinkPurpose.VerifyEmail, token, cancellationToken) is not { } to)
            {
                return null;
            }

            if (known is not null)
            {
                // Nobody has shown that the address is theirs yet, so whoever asks last decides on the password. Whoever
                // opens the link has to type it too: a stranger who registered this address first gets nothing out of it.
                await ReplaceUnverifiedPasswordAsync(known, hash, token, cancellationToken);
            }

            Post(AccountEmails.Verify(to, Options.SiteUrl!, token, Options.VerifyLinkLifetime, language));
            return null;
        }

        await MailResetAsync(email!, AccountEmails.AlreadyRegistered, language, cancellationToken);
        return null;
    }

    /// <summary>Another mail for somebody who has registered but not confirmed the address.</summary>
    public async Task<AccountProblem?> ResendVerificationAsync(string? email, string language, CancellationToken cancellationToken = default)
    {
        email = email?.Trim();
        if (!EmailAddress.IsValid(email))
        {
            return new AccountProblem("invalid_email");
        }

        if (await MailProblemAsync(cancellationToken) is { } noMail)
        {
            return noMail;
        }

        var token = OpaqueToken.Create();
        if (await AddLinkAsync(email!, LinkPurpose.VerifyEmail, token, cancellationToken) is { } to)
        {
            Post(AccountEmails.Verify(to, Options.SiteUrl!, token, Options.VerifyLinkLifetime, language));
        }

        return null;
    }

    /// <summary>
    /// The link shows that the address is theirs, the password that they are the one who registered it. Together that
    /// is a sign-in, so it is one.
    /// </summary>
    public async Task<SignIn> VerifyEmailAsync(string? token, string? password, SignInDevice device, CancellationToken cancellationToken = default)
    {
        if (await FindByLinkAsync(token, LinkPurpose.VerifyEmail, cancellationToken) is not { } account)
        {
            return SignIn.Refused("link_invalid");
        }

        if (!await IsPasswordAsync(account, password, cancellationToken))
        {
            return SignIn.Refused("invalid_credentials");
        }

        account.EmailVerifiedAt = timeProvider.GetUtcNow();
        if (!(await accounts.UpdateAsync(account)).Succeeded)
        {
            return SignIn.Refused("link_invalid");
        }

        await store.MarkLinkUsedAsync(OpaqueToken.Hash(token!), timeProvider.GetUtcNow(), cancellationToken);
        return await StartSessionAsync(account, device, null, cancellationToken);
    }

    // Signing in and out

    /// <param name="replacedToken">The session the browser had until now, if any; it ends.</param>
    public async Task<SignIn> SignInAsync(
        string? email, string? password, SignInDevice device, string? replacedToken, CancellationToken cancellationToken = default)
    {
        email = email?.Trim();
        var account = EmailAddress.IsValid(email) ? await accounts.FindByEmailAsync(email!) : null;
        if (!await IsPasswordAsync(account, password, cancellationToken))
        {
            return SignIn.Refused("invalid_credentials");
        }

        // Only told to somebody who knows the password.
        if (account!.EmailVerifiedAt is null)
        {
            return SignIn.Refused("email_unverified");
        }

        if (replacedToken is not null)
        {
            await SignOutAsync(replacedToken, cancellationToken);
        }

        return await StartSessionAsync(account, device, null, cancellationToken);
    }

    /// <returns>Null if the token is nobody's, or the session is over.</returns>
    public async Task<AccountSession?> FindSessionAsync(string token, CancellationToken cancellationToken = default)
    {
        if (!OpaqueToken.LooksLikeOne(token))
        {
            return null;
        }

        var now = timeProvider.GetUtcNow();
        var session = await store.FindSessionAsync(OpaqueToken.Hash(token), now, cancellationToken);
        if (session is not null && now - session.LastSeenAt >= SeenStep)
        {
            await store.TouchSessionAsync(session.Id, now, cancellationToken);
        }

        return session;
    }

    public async Task SignOutAsync(string token, CancellationToken cancellationToken = default) =>
        await TellAsync(await store.EndSessionAsync(OpaqueToken.Hash(token), timeProvider.GetUtcNow(), cancellationToken));

    /// <returns>False if the account has no such session.</returns>
    public async Task<bool> EndSessionAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken = default) =>
        await TellAsync(await store.EndSessionAsync(userId, sessionId, timeProvider.GetUtcNow(), cancellationToken));

    /// <returns>False if the account has no such device.</returns>
    public async Task<bool> RemoveDeviceAsync(Guid userId, Guid deviceId, CancellationToken cancellationToken = default) =>
        await TellAsync(await store.RemoveDeviceAsync(userId, deviceId, cancellationToken) ? new EndedSession(userId, deviceId) : null);

    /// <summary>A new stamp, and no session that has the old one is good any more; this one included.</summary>
    public async Task SignOutEverywhereAsync(Guid userId)
    {
        // Somebody else may be writing at the same moment; then once more with what is there now.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (await accounts.FindByIdAsync(userId.ToString()) is not { } account
                || (await accounts.UpdateSecurityStampAsync(account)).Succeeded)
            {
                await SilenceAsync(userId, null);
                return;
            }
        }

        throw new AccountStorageException("The sessions couldn't be ended.");
    }

    private async Task<bool> TellAsync(EndedSession? ended)
    {
        if (ended is not null)
        {
            await listener.SignedOutAsync(ended.UserId, ended.DeviceId);
        }

        return ended is not null;
    }

    /// <summary>The sessions are over already. Without a cancellation: what follows from that has to follow.</summary>
    private async Task SilenceAsync(Guid userId, Guid? exceptDeviceId)
    {
        try
        {
            await store.StopNotificationsAsync(userId, exceptDeviceId, CancellationToken.None);
        }
        finally
        {
            await listener.SignedOutEverywhereAsync(userId, exceptDeviceId);
        }
    }

    // Passwords

    /// <summary>Mails a link, if there is an account. The answer doesn't say whether there is.</summary>
    public async Task<AccountProblem?> ForgotPasswordAsync(string? email, string language, CancellationToken cancellationToken = default)
    {
        email = email?.Trim();
        if (!EmailAddress.IsValid(email))
        {
            return new AccountProblem("invalid_email");
        }

        if (await MailProblemAsync(cancellationToken) is { } noMail)
        {
            return noMail;
        }

        await MailResetAsync(email!, AccountEmails.Reset, language, cancellationToken);
        return null;
    }

    /// <summary>The link came to the address, so it also shows that the address is theirs. Every session ends.</summary>
    public async Task<AccountProblem?> ResetPasswordAsync(string? token, string? password, string language, CancellationToken cancellationToken = default)
    {
        if (await FindByLinkAsync(token, LinkPurpose.ResetPassword, cancellationToken) is not { } account)
        {
            return new AccountProblem("link_invalid");
        }

        if (PasswordRules.Check(password, account.Email) is { } problem)
        {
            return new AccountProblem(problem);
        }

        account.PasswordHash = await passwords.HashAsync(password!, cancellationToken);
        account.EmailVerifiedAt ??= timeProvider.GetUtcNow();
        // The new stamp voids the link in the same write. Of two at the same time one fails here, on the version.
        if (!(await accounts.UpdateSecurityStampAsync(account)).Succeeded)
        {
            return new AccountProblem("link_invalid");
        }

        await SilenceAsync(account.Id, null);
        await store.MarkLinkUsedAsync(OpaqueToken.Hash(token!), timeProvider.GetUtcNow(), cancellationToken);
        Post(AccountEmails.PasswordChanged(account.Email, Options.SiteUrl ?? "", language));
        return null;
    }

    /// <summary>Every session ends; the one it was changed in goes on as a new one.</summary>
    public async Task<SignIn> ChangePasswordAsync(
        AccountSession session, string? current, string? next, SignInDevice device, string language, CancellationToken cancellationToken = default)
    {
        var account = await accounts.FindByIdAsync(session.UserId.ToString());
        if (!await IsPasswordAsync(account, current, cancellationToken))
        {
            return SignIn.Refused("wrong_password");
        }

        if (PasswordRules.Check(next, account!.Email) is { } problem)
        {
            return SignIn.Refused(problem);
        }

        account.PasswordHash = await passwords.HashAsync(next!, cancellationToken);
        if (!(await accounts.UpdateSecurityStampAsync(account)).Succeeded)
        {
            return SignIn.Refused("try_again");
        }

        await SilenceAsync(account.Id, session.DeviceId);
        Post(AccountEmails.PasswordChanged(account.Email, Options.SiteUrl ?? "", language));
        return await StartSessionAsync(account, device with { Remember = session.Remembered }, session.DeviceId, cancellationToken);
    }

    /// <returns>False if the password is wrong.</returns>
    public async Task<bool> DeleteAsync(Guid userId, string? password, CancellationToken cancellationToken = default)
    {
        var account = await accounts.FindByIdAsync(userId.ToString());
        if (!await IsPasswordAsync(account, password, cancellationToken))
        {
            return false;
        }

        await store.DeleteAccountAsync(userId, cancellationToken);
        await listener.SignedOutEverywhereAsync(userId, null);
        LogDeleted();
        return true;
    }

    private async Task<SignIn> StartSessionAsync(Account account, SignInDevice device, Guid? deviceId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var token = OpaqueToken.Create();
        var csrfToken = OpaqueToken.Create();
        var expiresAt = now + (device.Remember ? Options.RememberedLifetime : Options.SessionLifetime);
        await store.AddSessionAsync(
            new NewSession(account.Id, account.SecurityStamp, OpaqueToken.Hash(token), csrfToken, device.Remember, now, expiresAt, device.Platform, device.Name, Options.MaxSessions),
            deviceId, cancellationToken);
        return new SignIn(null, new SessionTicket(token, csrfToken, device.Remember, expiresAt, account.Id, account.Email, account.CreatedAt));
    }

    private async Task<bool> IsPasswordAsync(Account? account, string? password, CancellationToken cancellationToken)
    {
        var result = await passwords.VerifyAsync(
            account?.PasswordHash, password is { Length: > 0 and <= PasswordRules.MaxLength } ? password : "-", cancellationToken);
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            // Hashed with weaker settings than today's. If this doesn't work out now, it does at the next sign-in.
            account!.PasswordHash = await passwords.HashAsync(password!, cancellationToken);
            if (!(await accounts.UpdateAsync(account)).Succeeded)
            {
                return false;
            }
        }

        return result != PasswordVerificationResult.Failed;
    }

    private async Task<Account?> FindByLinkAsync(string? token, LinkPurpose purpose, CancellationToken cancellationToken) =>
        OpaqueToken.LooksLikeOne(token)
        && await store.FindLinkAsync(OpaqueToken.Hash(token!), purpose, timeProvider.GetUtcNow(), cancellationToken) is { } userId
            ? await accounts.FindByIdAsync(userId.ToString())
            : null;

    /// <summary>The links from before carry the old stamp, so they end; the one just made gets the new one.</summary>
    private async Task ReplaceUnverifiedPasswordAsync(Account account, string hash, string token, CancellationToken cancellationToken)
    {
        account.PasswordHash = hash;
        if ((await accounts.UpdateSecurityStampAsync(account)).Succeeded)
        {
            await store.RestampLinkAsync(OpaqueToken.Hash(token), account.SecurityStamp, cancellationToken);
        }
    }

    /// <summary>Same for everybody, whatever address was asked about.</summary>
    private async Task<AccountProblem?> MailProblemAsync(CancellationToken cancellationToken)
    {
        if (!CanMail)
        {
            return new AccountProblem("mail_unavailable");
        }

        if (await store.CountLinksAsync(timeProvider.GetUtcNow().AddDays(-1), cancellationToken) < Options.MailsPerDay)
        {
            return null;
        }

        LogDayIsFull(Options.MailsPerDay);
        return new AccountProblem("mail_unavailable");
    }

    private Task<string?> AddLinkAsync(string email, LinkPurpose purpose, string token, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var lifetime = purpose == LinkPurpose.VerifyEmail ? Options.VerifyLinkLifetime : Options.ResetLinkLifetime;
        return store.AddLinkAsync(
            new NewLink(accounts.NormalizeEmail(email)!, purpose, OpaqueToken.Hash(token), now, now + lifetime, Options.MailCooldown, Options.MailsPerAccountPerDay),
            cancellationToken);
    }

    private async Task MailResetAsync(
        string email, Func<string, string, string, TimeSpan, string, EmailMessage> write, string language, CancellationToken cancellationToken)
    {
        var token = OpaqueToken.Create();
        if (await AddLinkAsync(email, LinkPurpose.ResetPassword, token, cancellationToken) is { } to)
        {
            Post(write(to, Options.SiteUrl!, token, Options.ResetLinkLifetime, language));
        }
    }

    private void Post(EmailMessage message)
    {
        if (mailer.IsConfigured && !outbox.Post(message))
        {
            LogOutboxFull();
        }
    }

    // Never an address, a link or an id: the log is read by others than the database.

    [LoggerMessage(Level = LogLevel.Information, Message = "An account was opened")]
    private partial void LogCreated();

    [LoggerMessage(Level = LogLevel.Information, Message = "An account was deleted")]
    private partial void LogDeleted();

    [LoggerMessage(Level = LogLevel.Warning, Message = "No more mails today: {Limit} links were sent within 24 hours (Accounts__MailsPerDay)")]
    private partial void LogDayIsFull(int limit);

    [LoggerMessage(Level = LogLevel.Error, Message = "A mail was dropped: too many are waiting to be sent")]
    private partial void LogOutboxFull();
}

/// <param name="Code">What the page finds its words by, such as "password_too_short".</param>
public sealed record AccountProblem(string Code);

/// <param name="Platform">"web" or "android".</param>
/// <param name="Name">Such as "iPhone · Safari".</param>
public sealed record SignInDevice(string Platform, string? Name, bool Remember);

/// <summary>Either a problem or a ticket.</summary>
public sealed record SignIn(string? Problem, SessionTicket? Ticket)
{
    public static SignIn Refused(string problem) => new(problem, null);
}

/// <summary>What the browser or phone gets, this once: only the token's hash is kept.</summary>
public sealed record SessionTicket(string Token, string CsrfToken, bool Remembered, DateTimeOffset ExpiresAt, Guid UserId, string Email, DateTimeOffset AccountCreatedAt);
