using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Notifications;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Infrastructure.Push;

/// <summary>
/// Sends notifications with the Web Push protocol: an encrypted message to the browser vendor's push service,
/// which wakes the site's service worker (frontend/public/sw.js) on the device, and that shows the notification.
/// </summary>
internal sealed partial class WebPushSender : IPushSender
{
    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private readonly PushServiceClient _client;
    private readonly VapidAuthentication _authentication;
    private readonly ILogger<WebPushSender> _logger;

    public WebPushSender(HttpClient httpClient, VapidKeys keys, VapidAuthentication authentication, ILogger<WebPushSender> logger)
    {
        // No waiting out a push service's "retry after": the notifier runs again in half a minute anyway.
        _client = new PushServiceClient(httpClient) { AutoRetryAfter = false };
        _authentication = authentication;
        _logger = logger;
        PublicKey = keys.PublicKey;
    }

    public string PublicKey { get; }

    public async Task<PushOutcome> SendAsync(PushSubscriber subscriber, PushNotification notification, CancellationToken cancellationToken = default)
    {
        // Checked when it came in, and once more here: a row in the database can be older than the check.
        if (!PushSubscriber.IsPushServiceEndpoint(subscriber.Endpoint))
        {
            LogNoPushService(subscriber.Id);
            return PushOutcome.Gone;
        }

        // The host is all that is ever logged of an address: the rest of it is what one sends to.
        var host = new Uri(subscriber.Endpoint).Host;
        try
        {
            var subscription = new PushSubscription { Endpoint = subscriber.Endpoint };
            subscription.SetKey(PushEncryptionKeyName.P256DH, subscriber.P256dh);
            subscription.SetKey(PushEncryptionKeyName.Auth, subscriber.Auth);

            // What sw.js reads.
            var payload = JsonSerializer.Serialize(new { notification.Title, notification.Body, notification.Url, notification.Tag, notification.Icon }, PayloadJson);
            var message = new PushMessage(payload)
            {
                TimeToLive = Math.Max(60, (int)notification.TimeToLive.TotalSeconds),
                Urgency = PushMessageUrgency.High,
            };

            await _client.RequestPushMessageDeliveryAsync(subscription, message, _authentication, cancellationToken);
            return PushOutcome.Sent;
        }
        catch (PushServiceClientException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden)
        {
            // 404/410: the browser no longer has the subscription. 403: it was made for another key of ours.
            return PushOutcome.Gone;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException)
        {
            // Corrupt subscription keys can never succeed on retry; drop the subscriber instead of retrying forever.
            LogBadKeys(subscriber.Id, ex.GetType().Name);
            return PushOutcome.Gone;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (MayHaveArrived(ex))
            {
                LogUnconfirmed(host, Describe(ex));
                return PushOutcome.Unconfirmed;
            }

            // Bad keys from the client, a push service that answers with an error or can't be reached.
            LogSendFailed(host, Describe(ex));
            return PushOutcome.Failed;
        }
    }

    /// <summary>
    /// True if the message may have reached the push service although no answer came back: the request timed out,
    /// or the connection broke after it was made. Then the phone has it more often than not (one goal arrived twice
    /// when this was retried). Not when the service answered with an error, or was never reached at all.
    /// </summary>
    internal static bool MayHaveArrived(Exception exception) => exception switch
    {
        PushServiceClientException => false,
        // HttpClient's own timeout; the caller's cancellation is let through before this is asked.
        OperationCanceledException => true,
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError } => false,
        HttpRequestException => true,
        _ => false,
    };

    /// <summary>The kind of problem without anybody's words: a push service's answer can repeat the address.</summary>
    internal static string Describe(Exception exception) => exception switch
    {
        PushServiceClientException refused => $"status {(int)refused.StatusCode}",
        HttpRequestException { StatusCode: { } status } => $"status {(int)status}",
        HttpRequestException request => request.HttpRequestError.ToString(),
        _ => exception.GetType().Name,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending a notification through {PushHost} failed: {Problem}")]
    private partial void LogSendFailed(string pushHost, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No answer from {PushHost} for a notification ({Problem}); taken as delivered, not sent again")]
    private partial void LogUnconfirmed(string pushHost, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Subscription {SubscriptionId} has unusable keys ({Problem}); removed")]
    private partial void LogBadKeys(Guid subscriptionId, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Subscription {SubscriptionId} has an address that is no push service's; removed")]
    private partial void LogNoPushService(Guid subscriptionId);
}
