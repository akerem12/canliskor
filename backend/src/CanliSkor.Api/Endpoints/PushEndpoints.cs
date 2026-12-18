using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Notifications;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CanliSkor.Api.Endpoints;

/// <summary>
/// What a browser sends to be notified: its push subscription and what it wants to hear about. The browser sends
/// the whole thing again on every visit and after every change, so one call both subscribes and updates.
/// The Android app sends the same with <paramref name="Token"/> in place of the subscription.
/// </summary>
/// <param name="Token">The app's Firebase registration token; a browser leaves it out.</param>
/// <param name="Language">"tr" or "en"; anything else gets English.</param>
/// <param name="TeamIds">Favourite teams, if alerts for them are on.</param>
/// <param name="MatchIds">Matches picked with the bell.</param>
/// <param name="MutedMatchIds">Matches of a favourite team muted with the bell.</param>
/// <param name="DeviceId">The browser's or app's own lasting id; one that doesn't look like one is left out.</param>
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
    IReadOnlyList<string>? MutedMatchIds = null);

public sealed record PushKeysRequest(string? P256dh, string? Auth);

public sealed record PushKeyResponse(string PublicKey);

public static class PushEndpoints
{
    /// <summary>More favourites than anyone has; keeps one request from filling the memory and the database.</summary>
    private const int MaxIds = 200;

    private const int MaxTextLength = 1000;

    private const int MaxFcmTokenLength = 4096;

    private const long MaxSubscriptionBodyBytes = 32 * 1024;

    public static IEndpointRouteBuilder MapPushEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/push").WithTags("Notifications");

        // The key a browser needs to subscribe. It changes if the server's key does, and the browser then subscribes anew.
        group.MapGet("/key", (HttpResponse response, IPushSender sender) =>
        {
            response.Headers.CacheControl = "no-store";
            return new PushKeyResponse(sender.PublicKey);
        });

        group.MapPut("/subscription", async Task<Results<NoContent, ValidationProblem, StatusCodeHttpResult>> (
            PushRegistrationRequest request, PushSubscriberRegistry registry, CancellationToken cancellationToken) =>
        {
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

            var subscriber = new PushSubscriber(
                fromApp ? request.Token! : request.Endpoint!,
                fromApp ? "" : request.Keys!.P256dh!,
                fromApp ? "" : request.Keys!.Auth!,
                request.Language == "tr" ? "tr" : "en",
                teamIds,
                matchIds,
                request.KickoffReminder,
                request.LineupAlerts,
                fromApp ? PushChannel.Fcm : PushChannel.Web,
                // Without a usable id the subscriber still gets everything, known by its address alone.
                PushSubscriber.IsDeviceId(request.DeviceId) ? request.DeviceId : null,
                mutedMatchIds);

            return await registry.RegisterAsync(subscriber, cancellationToken)
                ? TypedResults.NoContent()
                : TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        })
            .RequireRateLimiting(ApiHardening.PushRateLimitPolicy)
            .WithMaxRequestBodySize(MaxSubscriptionBodyBytes);

        // The endpoint (for the app: its token) is the secret that identifies the subscriber, so knowing it is
        // enough to remove it.
        group.MapDelete("/subscription", async (string endpoint, PushSubscriberRegistry registry, CancellationToken cancellationToken) =>
        {
            if (!string.IsNullOrWhiteSpace(endpoint) && endpoint.Length <= MaxFcmTokenLength)
            {
                await registry.RemoveAsync(endpoint, cancellationToken);
            }

            return TypedResults.NoContent();
        })
            .RequireRateLimiting(ApiHardening.PushRateLimitPolicy);

        return app;
    }

    /// <returns>Null if there are too many or one isn't a numeric id.</returns>
    private static HashSet<string>? Ids(IReadOnlyList<string>? ids)
    {
        ids ??= [];
        return ids.Count <= MaxIds && ids.All(id => id is { Length: > 0 and <= 15 } && id.All(char.IsAsciiDigit)) ? [.. ids] : null;
    }

    private static ValidationProblem Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
