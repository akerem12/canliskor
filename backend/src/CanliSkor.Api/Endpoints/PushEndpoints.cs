using CanliSkor.Api.Hubs;
using CanliSkor.Api.Security;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Accounts;
using CanliSkor.Core.Notifications;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CanliSkor.Api.Endpoints;

/// <summary>
/// What a browser sends to be notified: its push subscription and what it wants to hear about. The browser sends
/// the whole thing again on every visit and after every change. The Android app sends the same with
/// <paramref name="Token"/> in place of the subscription.
/// </summary>
/// <param name="Token">The app's Firebase registration token; a browser leaves it out.</param>
/// <param name="Language">"tr" or "en"; anything else gets English.</param>
/// <param name="TeamIds">Favourite teams, if alerts for them are on.</param>
/// <param name="MatchIds">Matches picked with the bell.</param>
/// <param name="MutedMatchIds">Matches of a favourite team muted with the bell.</param>
/// <param name="Players">Players followed, except the muted ones, each with what to be told about.</param>
/// <param name="QuietHours">When the device isn't to be disturbed; left out for never. Its own, also when it is an account's.</param>
/// <param name="HideScores">The device's notifications mustn't say how a match stands. The device's own, too.</param>
/// <param name="DeviceId">The browser's or app's own lasting id, a label only; one that doesn't look like one is left out.</param>
public sealed record PushRegistrationRequest(
    string? Endpoint,
    PushKeysRequest? Keys,
    string? Language,
    IReadOnlyList<string>? TeamIds,
    IReadOnlyList<string>? MatchIds,
    bool KickoffReminder,
    bool LineupAlerts,
    string? Token = null,
    string? DeviceId = null,
    IReadOnlyList<string>? MutedMatchIds = null,
    IReadOnlyList<PushPlayerRequest?>? Players = null,
    QuietHoursRequest? QuietHours = null,
    bool HideScores = false);

/// <summary>Whole hours from 0 to 23 on Istanbul's clock; across midnight if it ends earlier than it begins.</summary>
public sealed record QuietHoursRequest(int? From, int? To);

/// <param name="Id">The data source's id for the person.</param>
/// <param name="Alerts">Names of <see cref="PlayerAlertNames"/>.</param>
public sealed record PushPlayerRequest(string? Id, IReadOnlyList<string?>? Alerts);

public sealed record PushKeysRequest(string? P256dh, string? Auth);

public sealed record PushKeyResponse(string PublicKey);

/// <param name="Status">
/// "active": registered. "verify" (only for a Firebase token): the id and the secret are on their way to the phone as
/// a silent message, and nothing is registered until it uses them.
/// </param>
/// <param name="Id">With <paramref name="Secret"/>, what the browser changes and ends its subscription with.</param>
/// <param name="Secret">Told this once and never again.</param>
/// <param name="Storage">See <see cref="PushStorageResponse"/>.</param>
public sealed record PushRegistrationResponse(string Status, Guid? Id = null, string? Secret = null, string? Storage = null);

/// <param name="Storage">
/// "stored": in the database. "pending": in effect, but the database couldn't be reached; the server keeps trying
/// (answered with 202). "memory": the server has no database, a restart forgets it.
/// </param>
public sealed record PushStorageResponse(string Storage);

/// <summary>
/// Subscriptions to notifications. Making one hands out an id and a secret; changing or ending one takes both, the
/// secret in the header <see cref="SecretHeader"/>. Push addresses, tokens and secrets are never part of a URL,
/// where they would end up in logs.
/// </summary>
public static class PushEndpoints
{
    public const string SecretHeader = "X-Push-Secret";

    /// <summary>More favourites than anyone has; keeps one request from filling the memory and the database.</summary>
    private const int MaxIds = 200;

    private const int MaxTextLength = 1000;

    private const long MaxSubscriptionBodyBytes = 32 * 1024;

    /// <summary>The stored subscriptions arrive moments after a start. Until then nobody can be recognised.</summary>
    private static readonly TimeSpan LoadPatience = TimeSpan.FromSeconds(8);

    public static IEndpointRouteBuilder MapPushEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/push").WithTags("Notifications");

        // Every answer here is about one browser, and some hold its secret.
        group.AddEndpointFilter((context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return next(context);
        });

        // The key a browser needs to subscribe. It changes if the server's key does, and the browser then subscribes anew.
        group.MapGet("/key", (IPushSender sender) => new PushKeyResponse(sender.PublicKey))
            .RequireRateLimiting(RateLimits.Read);

        group.MapPost("/subscriptions", RegisterAsync)
            .RequireRateLimiting(RateLimits.PushRegistration)
            .WithMaxRequestBodySize(MaxSubscriptionBodyBytes);

        group.MapPut("/subscriptions/{id:guid}", UpdateAsync)
            .RequireRateLimiting(RateLimits.Push)
            .WithMaxRequestBodySize(MaxSubscriptionBodyBytes);

        group.MapDelete("/subscriptions/{id:guid}", RemoveAsync)
            .RequireRateLimiting(RateLimits.Push);

        return app;
    }

    /// <summary>For a browser or app that has no id and secret, or was told (404) that they aren't good any more.</summary>
    private static async Task<IResult> RegisterAsync(
        PushRegistrationRequest request, PushSubscriberRegistry registry, IPushTokenVerifier verifier, CancellationToken cancellationToken)
    {
        if (Read(request, out var subscriber) is { } problem)
        {
            return problem;
        }

        // Even without them a browser is registered, so it is notified while the database is away; when it is back,
        // the two are put together.
        await registry.WaitUntilLoadedAsync(LoadPatience, cancellationToken);

        if (subscriber.Channel == PushChannel.Fcm)
        {
            if (registry.OpenClaim(subscriber.Endpoint) is not { } claim)
            {
                return TypedResults.Problem("A message is on its way to this phone already.", statusCode: StatusCodes.Status429TooManyRequests);
            }

            switch (await verifier.SendClaimAsync(subscriber.Endpoint, claim, cancellationToken))
            {
                case PushOutcome.Sent or PushOutcome.Unconfirmed:
                    return TypedResults.Accepted((string?)null, new PushRegistrationResponse("verify"));
                case PushOutcome.Gone:
                    registry.WithdrawClaim(subscriber.Endpoint);
                    return Invalid("token", "Firebase doesn't know this registration token.");
                default:
                    registry.WithdrawClaim(subscriber.Endpoint);
                    return Unavailable();
            }
        }

        var registration = await registry.RegisterAsync(subscriber, cancellationToken);
        if (registration.Status != PushRegistrationStatus.Accepted)
        {
            return Refusal(registration.Status);
        }

        var response = new PushRegistrationResponse("active", registration.Id, registration.Secret, NameOf(registration.Storage));
        return registration.Storage == PushStorage.Pending ? TypedResults.Accepted((string?)null, response) : TypedResults.Ok(response);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, PushRegistrationRequest request, HttpRequest http, PushSubscriberRegistry registry, CancellationToken cancellationToken)
    {
        if (Read(request, out var subscriber) is { } problem)
        {
            return problem;
        }

        // Not there in time: "unknown" is the right answer, the browser then registers anew.
        await registry.WaitUntilLoadedAsync(LoadPatience, cancellationToken);

        var registration = await registry.UpdateAsync(id, http.Headers[SecretHeader], subscriber, cancellationToken);
        return registration.Status == PushRegistrationStatus.Accepted ? Kept(registration.Storage) : Refusal(registration.Status);
    }

    /// <summary>
    /// Makes a subscription the account's whose session the request has (<see cref="MeEndpoints"/>). It takes both: the
    /// session says whose it becomes, the secret that it is this very browser or phone. An address or a token alone is
    /// proof of neither. What the device is told about is up to the account from then on; ids in the body don't count.
    /// </summary>
    internal static async Task<IResult> LinkAsync(
        Guid id, PushRegistrationRequest request, HttpContext context, PushSubscriberRegistry registry,
        IAccountStore store, AccountService accounts, AccountEvents events, TimeProvider time, CancellationToken cancellationToken)
    {
        if (Read(request with { TeamIds = null, MatchIds = null, MutedMatchIds = null, Players = null }, out var subscriber) is { } problem)
        {
            return problem;
        }

        if (!await registry.WaitUntilLoadedAsync(LoadPatience, cancellationToken))
        {
            return Unavailable();
        }

        var (session, token) = context.SignedIn();
        var secret = context.Request.Headers[SecretHeader];
        if (!registry.CanBelongTo(session.UserId, id, secret))
        {
            return TypedResults.NotFound();
        }

        // The database first: from here on signing out finds this device. Not there yet: it is still to be written.
        if (!await store.UseDeviceAsync(session.Id, id, time.GetUtcNow(), cancellationToken))
        {
            return Unavailable();
        }

        var registration = await registry.UpdateAsync(id, secret, subscriber with { AccountId = session.UserId }, cancellationToken);
        if (registration.Status != PushRegistrationStatus.Accepted)
        {
            return Refusal(registration.Status);
        }

        // Signed out in this very moment, before there was anything to silence?
        if (await accounts.FindSessionAsync(token, cancellationToken) is null)
        {
            await registry.ForgetDeviceAsync(session.UserId, id, CancellationToken.None);
            return SessionAccess.Problem(StatusCodes.Status401Unauthorized, "signed_out");
        }

        context.RequestServices.GetRequiredService<AccountConnections>().Rename(session.UserId, session.DeviceId, id);
        await events.RefreshWishesAsync(session.UserId, cancellationToken);
        return Kept(registration.Storage);
    }

    private static async Task<IResult> RemoveAsync(
        Guid id, HttpRequest http, PushSubscriberRegistry registry, CancellationToken cancellationToken)
    {
        // Here "unknown" would be taken for "already gone", while the row is still in the database.
        if (!await registry.WaitUntilLoadedAsync(LoadPatience, cancellationToken))
        {
            return Unavailable();
        }

        return await registry.RemoveAsync(id, http.Headers[SecretHeader], cancellationToken) switch
        {
            null => TypedResults.NotFound(),
            PushStorage.Pending => Kept(PushStorage.Pending),
            _ => TypedResults.NoContent(),
        };
    }

    /// <returns>What is wrong with the request; null if nothing is.</returns>
    private static IResult? Read(PushRegistrationRequest request, out PushSubscriber subscriber)
    {
        subscriber = null!;

        // The Android app sends its Firebase token, a browser its push subscription.
        var fromApp = !string.IsNullOrEmpty(request.Token);
        if (fromApp && !PushSubscriber.IsFcmToken(request.Token))
        {
            return Invalid("token", "Not a Firebase registration token.");
        }

        if (!fromApp && (!PushSubscriber.IsPushServiceEndpoint(request.Endpoint) || request.Endpoint!.Length > MaxTextLength))
        {
            return Invalid("endpoint", "Not a browser push service address.");
        }

        if (!fromApp && (!PushSubscriber.IsValidPushKey(request.Keys?.P256dh, 65, requiredFirstByte: 0x04)
            || !PushSubscriber.IsValidPushKey(request.Keys?.Auth, 16)))
        {
            return Invalid("keys", "The subscription's p256dh and auth keys must be valid Web Push keys.");
        }

        var teamIds = Ids(request.TeamIds);
        var matchIds = Ids(request.MatchIds);
        var mutedMatchIds = Ids(request.MutedMatchIds);
        if (teamIds is null || matchIds is null || mutedMatchIds is null)
        {
            return Invalid("ids", $"At most {MaxIds} numeric team and match ids.");
        }

        if (request.Players?.Count > PushSubscriber.MaxPlayers || request.Players?.All(player => IsId(player?.Id)) == false)
        {
            return Invalid("players", $"At most {PushSubscriber.MaxPlayers} players with numeric ids.");
        }

        var players = new Dictionary<string, PlayerAlerts>(StringComparer.Ordinal);
        foreach (var player in request.Players ?? [])
        {
            if (PlayerAlertNames.Parse(player!.Alerts) is not PlayerAlerts.None and var alerts)
            {
                players[player.Id!] = alerts;
            }
        }

        var quiet = QuietHours.Between(request.QuietHours?.From, request.QuietHours?.To);
        if (quiet is null && request.QuietHours is not null)
        {
            return Invalid("quietHours", "Two different hours from 0 to 23.");
        }

        subscriber = new PushSubscriber(
            fromApp ? request.Token! : request.Endpoint!,
            fromApp ? "" : request.Keys!.P256dh!,
            fromApp ? "" : request.Keys!.Auth!,
            request.Language == "tr" ? "tr" : "en",
            teamIds,
            matchIds,
            request.KickoffReminder,
            request.LineupAlerts,
            fromApp ? PushChannel.Fcm : PushChannel.Web,
            PushSubscriber.IsDeviceId(request.DeviceId) ? request.DeviceId : null,
            mutedMatchIds)
        {
            Players = players,
            Quiet = quiet,
            HideScores = request.HideScores,
        };
        return null;
    }

    /// <returns>Null if there are too many or one isn't a numeric id.</returns>
    private static HashSet<string>? Ids(IReadOnlyList<string>? ids)
    {
        ids ??= [];
        return ids.Count <= MaxIds && ids.All(IsId) ? [.. ids] : null;
    }

    private static bool IsId(string? id) => id is { Length: > 0 and <= 15 } && id.All(char.IsAsciiDigit);

    private static IResult Kept(PushStorage storage)
    {
        var response = new PushStorageResponse(NameOf(storage));
        return storage == PushStorage.Pending ? TypedResults.Accepted((string?)null, response) : TypedResults.Ok(response);
    }

    private static string NameOf(PushStorage storage) => storage switch
    {
        PushStorage.Stored => "stored",
        PushStorage.MemoryOnly => "memory",
        _ => "pending",
    };

    private static IResult Refusal(PushRegistrationStatus status) => status switch
    {
        PushRegistrationStatus.Unknown => TypedResults.NotFound(),
        PushRegistrationStatus.Conflict => TypedResults.Problem(
            "This address belongs to another subscription.", statusCode: StatusCodes.Status409Conflict),
        _ => Unavailable(),
    };

    private static ProblemHttpResult Unavailable() =>
        TypedResults.Problem("Notifications can't be set up right now.", statusCode: StatusCodes.Status503ServiceUnavailable);

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
