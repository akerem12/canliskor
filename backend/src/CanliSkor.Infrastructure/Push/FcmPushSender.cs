using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Notifications;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Infrastructure.Push;

/// <summary>
/// Sends notifications to the Android app through Firebase Cloud Messaging (the HTTP v1 API). Android shows the
/// notification by itself while the app is closed or in the background; a tap opens the app, which reads the
/// page to open from the message's data (frontend/src/native/notifications.ts).
/// </summary>
internal sealed partial class FcmPushSender(HttpClient httpClient, FirebaseAccessTokens tokens, ILogger<FcmPushSender> logger) : IPushTokenVerifier
{
    /// <summary>The notification channel the app creates on the phone; its settings there decide sound and pop-up.</summary>
    public const string AndroidChannelId = "matches";

    // A notification without a crest leaves "image" out rather than sending it empty.
    private static readonly JsonSerializerOptions MessageJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public Task<PushOutcome> SendAsync(PushSubscriber subscriber, PushNotification notification, CancellationToken cancellationToken) =>
        SendMessageAsync(new
        {
            token = subscriber.Endpoint,
            // The image (the team's crest) shows beside the text, and larger when the notification is opened up.
            notification = new { title = notification.Title, body = notification.Body, image = notification.Icon },
            // Read by the app: where a tap leads, and the same again for when the app is open and has to
            // show the notification itself.
            data = new { url = notification.Url, tag = notification.Tag, title = notification.Title, body = notification.Body },
            android = new
            {
                priority = "HIGH",
                ttl = $"{Math.Max(60, (int)notification.TimeToLive.TotalSeconds)}s",
                // The same tag replaces the earlier notification instead of adding a second one.
                notification = new { tag = notification.Tag, channel_id = AndroidChannelId },
            },
        }, cancellationToken);

    /// <summary>Data only, so the phone shows nothing; the open app picks it up.</summary>
    public Task<PushOutcome> SendClaimAsync(string token, PushClaim claim, CancellationToken cancellationToken = default) =>
        SendMessageAsync(new
        {
            token,
            data = new { subscriptionId = claim.Id.ToString(), subscriptionSecret = claim.Secret },
            android = new { priority = "HIGH", ttl = "300s" },
        }, cancellationToken);

    private async Task<PushOutcome> SendMessageAsync(object message, CancellationToken cancellationToken)
    {
        try
        {
            var accessToken = await tokens.GetAsync(cancellationToken);
            if (accessToken is null)
            {
                // Not configured (said once at startup). It stays open and is sent once the key is there.
                return PushOutcome.Failed;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://fcm.googleapis.com/v1/projects/{tokens.ProjectId}/messages:send");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            request.Content = JsonContent.Create(new { message }, options: MessageJson);

            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return PushOutcome.Sent;
            }

            var problem = await response.Content.ReadAsStringAsync(cancellationToken);
            if (IsGone(response.StatusCode, problem))
            {
                return PushOutcome.Gone;
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                tokens.Forget(accessToken);
            }

            LogRefused((int)response.StatusCode, ErrorCode(problem));
            return PushOutcome.Failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (WebPushSender.MayHaveArrived(ex))
            {
                LogUnconfirmed(WebPushSender.Describe(ex));
                return PushOutcome.Unconfirmed;
            }

            LogSendFailed(WebPushSender.Describe(ex));
            return PushOutcome.Failed;
        }
    }

    /// <summary>
    /// True if Firebase says this phone will never be reached with this token: the app was uninstalled or got a
    /// new token, the token belongs to another project, or it isn't a token at all. Anything else (our key lacking
    /// a permission, a malformed message, Firebase being down) is our problem and must not cost a subscriber.
    /// </summary>
    internal static bool IsGone(HttpStatusCode status, string problem) =>
        problem.Contains("UNREGISTERED", StringComparison.Ordinal)
        || problem.Contains("SENDER_ID_MISMATCH", StringComparison.Ordinal)
        || (status == HttpStatusCode.BadRequest && problem.Contains("registration token", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Firebase's own name for the problem, such as QUOTA_EXCEEDED: a word of capitals from its documentation. The
    /// answer's text is never logged, it can repeat the token and the message.
    /// </summary>
    internal static string ErrorCode(string answer)
    {
        try
        {
            using var json = JsonDocument.Parse(answer);
            if (!json.RootElement.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object)
            {
                return "no code";
            }

            if (error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var detail in details.EnumerateArray())
                {
                    if (detail.ValueKind == JsonValueKind.Object && detail.TryGetProperty("errorCode", out var code) && IsCode(code))
                    {
                        return code.GetString()!;
                    }
                }
            }

            return error.TryGetProperty("status", out var status) && IsCode(status) ? status.GetString()! : "no code";
        }
        catch (JsonException)
        {
            return "no code";
        }
    }

    private static bool IsCode(JsonElement element) =>
        element.ValueKind == JsonValueKind.String
        && element.GetString() is { Length: > 0 and <= 40 } text
        && text.All(c => char.IsAsciiLetterUpper(c) || c == '_');

    [LoggerMessage(Level = LogLevel.Warning, Message = "Firebase refused a notification with {Status} ({Code})")]
    private partial void LogRefused(int status, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending a notification through Firebase failed: {Problem}")]
    private partial void LogSendFailed(string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No answer from Firebase for a notification ({Problem}); taken as delivered, not sent again")]
    private partial void LogUnconfirmed(string problem);
}
