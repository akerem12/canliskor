using CanliSkor.Api.Security;
using CanliSkor.Core.Accounts;
using CanliSkor.Core.Security;
using Microsoft.Extensions.Options;

namespace CanliSkor.Api.Endpoints;

/// <param name="Language">Of the mail: "tr", anything else is English.</param>
public sealed record RegisterRequest(string? Email, string? Password, string? Language);

public sealed record MailRequest(string? Email, string? Language);

public sealed record LoginRequest(string? Email, string? Password, bool Remember);

/// <param name="Token">From the mailed link.</param>
public sealed record VerifyEmailRequest(string? Token, string? Password, bool Remember);

public sealed record ResetPasswordRequest(string? Token, string? Password, string? Language);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword, string? Language);

/// <param name="Accounts">False if this server has no accounts at all.</param>
/// <param name="Registration">False if it can't send mails: then no new account and no new password.</param>
/// <param name="ContactEmail">Whom to write to about one's data.</param>
/// <param name="User">Null for a visitor.</param>
/// <param name="CsrfToken">For the page's memory only; every request that changes something has to show it.</param>
public sealed record SessionResponse(bool Accounts, bool Registration, string? ContactEmail, UserResponse? User, string? CsrfToken);

/// <param name="Key">
/// For a device to tell accounts apart by, such as whose a half-finished transfer is, without noting down an address. It
/// opens nothing and can't be turned back into the account's id.
/// </param>
public sealed record UserResponse(string Email, DateTimeOffset CreatedAt, string Key)
{
    public static UserResponse Of(Guid userId, string email, DateTimeOffset createdAt) =>
        new(email, createdAt, OpaqueToken.Hash($"account key {userId:N}")[..16]);
}

/// <param name="Token">Only for the Android app, which keeps it in the key store. A browser gets a cookie.</param>
public sealed record SignInResponse(UserResponse User, string? CsrfToken, string? Token);

public sealed record CsrfResponse(string CsrfToken);

/// <summary>
/// Registering, signing in and out, passwords. Every refusal has a <c>code</c> the page finds its words by, and none
/// tells whether an address has an account.
/// </summary>
public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapAccountGroup("/api/auth", "Accounts");
        if (!app.ServiceProvider.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IAccountStore)))
        {
            group.MapGet("/session", (IOptions<AccountOptions> options) => new SessionResponse(false, false, options.Value.ContactEmail, null, null))
                .RequireRateLimiting(RateLimits.Read);
            foreach (var prefix in (string[])["/api/auth", "/api/me"])
            {
                app.MapAccountGroup(prefix, "Accounts").Map("/{**rest}", () => SessionAccess.Problem(StatusCodes.Status503ServiceUnavailable, "no_accounts"))
                    .RequireRateLimiting(RateLimits.Read);
            }

            return app;
        }

        // A visitor without a session costs no question to the database.
        group.MapGet("/session", (HttpContext context, AccountService accounts, IOptions<AccountOptions> options) =>
        {
            var session = context.Features.Get<SignedIn>()?.Session;
            if (session is null)
            {
                SessionAccess.RemoveCookie(context);
            }

            return new SessionResponse(
                true, accounts.CanMail, options.Value.ContactEmail,
                session is null ? null : UserResponse.Of(session.UserId, session.Email, session.AccountCreatedAt),
                context.Features.Get<CsrfSession>() is null ? null : session!.CsrfToken);
        }).WithSession().RequireRateLimiting(RateLimits.Account);

        group.MapGet("/csrf", (HttpContext context) => new CsrfResponse(context.SignedIn().Session.CsrfToken))
            .RequireSession().RequireRateLimiting(RateLimits.Account);

        // Always the same answer for an address that could be one: the mailbox gets to know the rest.
        group.MapPost("/register", async (RegisterRequest request, AccountService accounts, CancellationToken ct) =>
            await accounts.RegisterAsync(request.Email, request.Password, Language(request.Language), ct) is { } problem
                ? AccountAnswers.Refusal(problem.Code)
                : TypedResults.Accepted((string?)null))
            .RequireRateLimiting(RateLimits.Mail);

        group.MapPost("/resend-verification", async (MailRequest request, AccountService accounts, CancellationToken ct) =>
            await accounts.ResendVerificationAsync(request.Email, Language(request.Language), ct) is { } problem
                ? AccountAnswers.Refusal(problem.Code)
                : TypedResults.Accepted((string?)null))
            .RequireRateLimiting(RateLimits.Mail);

        group.MapPost("/forgot-password", async (MailRequest request, AccountService accounts, CancellationToken ct) =>
            await accounts.ForgotPasswordAsync(request.Email, Language(request.Language), ct) is { } problem
                ? AccountAnswers.Refusal(problem.Code)
                : TypedResults.Accepted((string?)null))
            .RequireRateLimiting(RateLimits.Mail);

        group.MapPost("/verify-email", async (VerifyEmailRequest request, HttpContext context, AccountService accounts, CancellationToken ct) =>
            Answer(context, await accounts.VerifyEmailAsync(request.Token, request.Password, DeviceOf(context, request.Remember), ct)))
            .RequireRateLimiting(RateLimits.Password);

        group.MapPost("/login", async (LoginRequest request, HttpContext context, AccountService accounts, PasswordAttempts attempts, CancellationToken ct) =>
            attempts.IsOneTooMany(context, request.Email)
                ? AccountAnswers.TooManyAttempts(context)
                : Answer(context, await accounts.SignInAsync(
                    request.Email, request.Password, DeviceOf(context, request.Remember), SessionAccess.TokenOf(context), ct)))
            .RequireRateLimiting(RateLimits.Password);

        group.MapPost("/reset-password", async (ResetPasswordRequest request, AccountService accounts, CancellationToken ct) =>
            await accounts.ResetPasswordAsync(request.Token, request.Password, Language(request.Language), ct) is { } problem
                ? AccountAnswers.Refusal(problem.Code)
                : TypedResults.NoContent())
            .RequireRateLimiting(RateLimits.Password);

        group.MapPost("/change-password", async (
            ChangePasswordRequest request, HttpContext context, AccountService accounts, PasswordAttempts attempts, CancellationToken ct) =>
        {
            var session = context.SignedIn().Session;
            return attempts.IsOneTooMany(context, session.UserId.ToString())
                ? AccountAnswers.TooManyAttempts(context)
                : Answer(context, await accounts.ChangePasswordAsync(
                    session, request.CurrentPassword, request.NewPassword, DeviceOf(context, session.Remembered), Language(request.Language), ct));
        }).RequireSession().RequireRateLimiting(RateLimits.Password);

        // Works without a session too: somebody who is signed out already is what they want to be.
        group.MapPost("/logout", async (HttpContext context, AccountService accounts, CancellationToken ct) =>
        {
            if (context.Features.Get<SignedIn>() is { } signedIn)
            {
                await accounts.SignOutAsync(signedIn.Token, ct);
            }

            SessionAccess.RemoveCookie(context);
            return TypedResults.NoContent();
        }).WithSession().RequireCsrfToken().RequireRateLimiting(RateLimits.Account);

        group.MapPost("/logout-all", async (HttpContext context, AccountService accounts) =>
        {
            await accounts.SignOutEverywhereAsync(context.SignedIn().Session.UserId);
            SessionAccess.RemoveCookie(context);
            return TypedResults.NoContent();
        }).RequireSession().RequireRateLimiting(RateLimits.Account);

        return app;
    }

    private static IResult Answer(HttpContext context, SignIn signIn)
    {
        if (signIn.Ticket is not { } ticket)
        {
            return AccountAnswers.Refusal(signIn.Problem!);
        }

        var user = UserResponse.Of(ticket.UserId, ticket.Email, ticket.AccountCreatedAt);
        if (SessionAccess.IsFromApp(context))
        {
            return TypedResults.Ok(new SignInResponse(user, null, ticket.Token));
        }

        SessionAccess.SetCookie(context, ticket);
        return TypedResults.Ok(new SignInResponse(user, ticket.CsrfToken, null));
    }

    private static SignInDevice DeviceOf(HttpContext context, bool remember)
    {
        var isApp = SessionAccess.IsFromApp(context);
        return new SignInDevice(isApp ? "android" : "web", DeviceNames.From(context.Request.Headers.UserAgent, isApp), remember);
    }

    private static string Language(string? language) => language == "tr" ? "tr" : "en";
}
