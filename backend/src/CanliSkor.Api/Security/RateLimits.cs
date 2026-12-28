using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace CanliSkor.Api.Security;

/// <summary>
/// How much one visitor may ask for, by what an answer costs. What data sources get from everybody together is
/// limited elsewhere (RequestBudget).
/// </summary>
public static class RateLimits
{
    /// <summary>Answers from memory. Far above what a page needs; stops only floods.</summary>
    public const string Read = "read";
    public const int ReadsPerMinute = 300;

    /// <summary>May have to ask a data source first.</summary>
    public const string OnDemand = "on-demand";
    public const int OnDemandPerMinute = 120;

    /// <summary>Several look-ups at once.</summary>
    public const string Players = "players";
    public const int PlayersPerMinute = 30;

    /// <summary>A day's matches: today's are in memory, another day's may have to be asked for.</summary>
    public const string MatchDay = "match-day";

    /// <summary>Changes a subscription.</summary>
    public const string Push = "push";
    public const int PushesPerMinute = 30;

    /// <summary>Makes a new subscription, which takes up room and may send a message to a phone.</summary>
    public const string PushRegistration = "push-registration";
    public const int PushRegistrationsPerMinute = 10;

    /// <summary>Takes a password or the secret of a link. What one account gets on top is <see cref="PasswordAttempts"/>'s.</summary>
    public const string Password = "password";
    public const int PasswordsPerMinute = 10;

    /// <summary>May send a mail to an address that anybody can type.</summary>
    public const string Mail = "mail";
    public const int MailsPerQuarterHour = 6;

    /// <summary>Asks the database about the visitor's own account.</summary>
    public const string Account = "account";
    public const int AccountsPerMinute = 120;

    /// <summary>Live connections open at once. High, because everyone in one office or on one mobile network can look like one visitor.</summary>
    public const string Hub = "hub";
    public const int HubConnections = 100;

    /// <summary>
    /// Visitors are spread over this many counters, so a flood from made-up IPv6 networks can't fill the memory with
    /// them. Two visitors in the same one share their limit: as good as never, and a different pair after each start.
    /// </summary>
    private const int Buckets = 65_536;

    public static IServiceCollection AddRateLimits(this IServiceCollection services) =>
        services.AddSingleton<PasswordAttempts>().AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, _) =>
            {
                var wait = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : TimeSpan.FromSeconds(30);
                context.HttpContext.Response.Headers.RetryAfter =
                    Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                await Results.Problem(
                    title: "Too many requests",
                    detail: "Please slow down and try again shortly.",
                    statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(context.HttpContext);
            };

            options.AddPolicy(Read, context => PerMinute(context, ReadsPerMinute));
            options.AddPolicy(OnDemand, context => PerMinute(context, OnDemandPerMinute));
            options.AddPolicy(Players, context => PerMinute(context, PlayersPerMinute));
            options.AddPolicy(MatchDay, context => context.Request.Query.ContainsKey("date")
                ? PerMinute(context, OnDemandPerMinute, firstBucket: Buckets)
                : PerMinute(context, ReadsPerMinute));
            options.AddPolicy(Push, context => PerMinute(context, PushesPerMinute));
            options.AddPolicy(PushRegistration, context => PerMinute(context, PushRegistrationsPerMinute));
            options.AddPolicy(Password, context => PerMinute(context, PasswordsPerMinute));
            options.AddPolicy(Mail, context => RateLimitPartition.GetFixedWindowLimiter(
                Bucket(context),
                static _ => new FixedWindowRateLimiterOptions { PermitLimit = MailsPerQuarterHour, Window = TimeSpan.FromMinutes(15), QueueLimit = 0 }));
            options.AddPolicy(Account, context => PerMinute(context, AccountsPerMinute));
            options.AddPolicy(Hub, context => RateLimitPartition.GetConcurrencyLimiter(
                Bucket(context), static _ => new ConcurrencyLimiterOptions { PermitLimit = HubConnections, QueueLimit = 0 }));
        });

    /// <param name="firstBucket">Keeps two limits within one policy apart.</param>
    private static RateLimitPartition<int> PerMinute(HttpContext context, int permits, int firstBucket = 0) =>
        RateLimitPartition.GetFixedWindowLimiter(
            firstBucket + Bucket(context),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

    // A string's hash differs from one start to the next, so nobody can work out who shares a counter with whom.
    private static int Bucket(HttpContext context) => (int)((uint)VisitorAddress.LimitKey(context).GetHashCode() % Buckets);
}
