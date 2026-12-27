using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CanliSkor.Core.Abstractions;
using CanliSkor.Core.Notifications;
using CanliSkor.Infrastructure.Push;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CanliSkor.Infrastructure.Tests.Push;

public sealed class FcmPushSenderTests : IDisposable
{
    private const string DeviceToken = "dYv3example-token_0123456789:APA91bExampleExampleExample";

    private static readonly PushNotification Reminder =
        new("Match Reminder: Home vs Away", "Kickoff in 30 minutes!", "/?league=tur.1&match=7", "7:reminder", TimeSpan.FromMinutes(30));

    private readonly RSA _key = RSA.Create(2048);
    private readonly FakeGoogle _google = new();
    private readonly RecordingLogger<FcmPushSender> _log = new();

    public void Dispose() => _key.Dispose();

    [Fact]
    public async Task Sends_the_notification_to_the_phone_with_an_access_token_from_google()
    {
        var outcome = await Sender().SendAsync(Phone(), Reminder, CancellationToken.None);

        Assert.Equal(PushOutcome.Sent, outcome);
        var send = Assert.Single(_google.Sends);
        Assert.Equal("https://fcm.googleapis.com/v1/projects/canliskor-test/messages:send", send.Url);
        Assert.Equal("Bearer access-1", send.Authorization);

        var message = send.Body.GetProperty("message");
        Assert.Equal(DeviceToken, message.GetProperty("token").GetString());
        Assert.Equal("Match Reminder: Home vs Away", message.GetProperty("notification").GetProperty("title").GetString());
        Assert.Equal("/?league=tur.1&match=7", message.GetProperty("data").GetProperty("url").GetString());
        var android = message.GetProperty("android");
        Assert.Equal("1800s", android.GetProperty("ttl").GetString());
        Assert.Equal("7:reminder", android.GetProperty("notification").GetProperty("tag").GetString());
        Assert.Equal("matches", android.GetProperty("notification").GetProperty("channel_id").GetString());
    }

    [Fact]
    public async Task A_team_crest_goes_along_as_the_image_and_is_left_out_when_there_is_none()
    {
        const string crest = "https://a.espncdn.com/i/teamlogos/soccer/500/436.png";
        await Sender().SendAsync(Phone(), Reminder with { Icon = crest }, CancellationToken.None);
        await Sender().SendAsync(Phone(), Reminder, CancellationToken.None);

        Assert.Equal(crest, _google.Sends[0].Body.GetProperty("message").GetProperty("notification").GetProperty("image").GetString());
        Assert.False(_google.Sends[1].Body.GetProperty("message").GetProperty("notification").TryGetProperty("image", out _));
    }

    [Fact]
    public async Task The_note_to_google_is_signed_with_the_accounts_key()
    {
        await Sender().SendAsync(Phone(), Reminder, CancellationToken.None);

        var parts = Assert.Single(_google.Assertions).Split('.');
        Assert.True(_key.VerifyData(
            Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
        Assert.Equal("push@canliskor-test.iam.gserviceaccount.com", claims.RootElement.GetProperty("iss").GetString());
        Assert.Equal("https://oauth2.googleapis.com/token", claims.RootElement.GetProperty("aud").GetString());
    }

    [Fact]
    public async Task The_access_token_is_asked_for_once_and_reused()
    {
        var sender = Sender();

        await sender.SendAsync(Phone(), Reminder, CancellationToken.None);
        await sender.SendAsync(Phone(), Reminder, CancellationToken.None);

        Assert.Single(_google.Assertions);
        Assert.Equal(2, _google.Sends.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, """{"error":{"status":"NOT_FOUND","details":[{"errorCode":"UNREGISTERED"}]}}""", PushOutcome.Gone)]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"status":"PERMISSION_DENIED","details":[{"errorCode":"SENDER_ID_MISMATCH"}]}}""", PushOutcome.Gone)]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"message":"The registration token is not a valid FCM registration token"}}""", PushOutcome.Gone)]
    // Our own doing: none of these may cost a subscriber.
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"message":"Invalid JSON payload received."}}""", PushOutcome.Failed)]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"status":"PERMISSION_DENIED","message":"Firebase Cloud Messaging API has not been used"}}""", PushOutcome.Failed)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", PushOutcome.Failed)]
    public async Task What_firebase_answers_decides_whether_the_phone_is_kept(HttpStatusCode status, string body, PushOutcome expected)
    {
        _google.SendAnswer = (status, body);

        Assert.Equal(expected, await Sender().SendAsync(Phone(), Reminder, CancellationToken.None));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("""{"project_id":"p","client_email":"e","private_key":"not a key"}""")]
    public async Task Without_a_usable_service_account_nothing_is_sent_and_nobody_is_dropped(string? serviceAccount)
    {
        var outcome = await Sender(serviceAccount, configured: false).SendAsync(Phone(), Reminder, CancellationToken.None);

        Assert.Equal(PushOutcome.Failed, outcome);
        Assert.Empty(_google.Assertions);
        Assert.Empty(_google.Sends);
    }

    [Fact]
    public async Task Unconfirmed_when_firebase_times_out_so_the_phone_is_not_told_twice()
    {
        _google.ThrowOnSend = new TaskCanceledException("HttpClient timeout");

        var outcome = await Sender().SendAsync(Phone(), Reminder, CancellationToken.None);

        Assert.Equal(PushOutcome.Unconfirmed, outcome);
    }

    [Fact]
    public async Task A_claim_goes_to_the_phone_silently()
    {
        var claim = new PushClaim(Guid.NewGuid(), "the-secret");

        Assert.Equal(PushOutcome.Sent, await Sender().SendClaimAsync(DeviceToken, claim));

        var message = Assert.Single(_google.Sends).Body.GetProperty("message");
        Assert.Equal(DeviceToken, message.GetProperty("token").GetString());
        Assert.Equal(claim.Id.ToString(), message.GetProperty("data").GetProperty("subscriptionId").GetString());
        Assert.Equal("the-secret", message.GetProperty("data").GetProperty("subscriptionSecret").GetString());
        // With either of these Android would show something.
        Assert.False(message.TryGetProperty("notification", out _));
        Assert.False(message.GetProperty("android").TryGetProperty("notification", out _));
    }

    [Fact]
    public async Task Firebases_answer_is_logged_by_its_code_and_never_word_for_word()
    {
        _google.SendAnswer = (HttpStatusCode.TooManyRequests, $$$"""
            {"error":{"status":"RESOURCE_EXHAUSTED","message":"token {{{DeviceToken}}} over quota","details":[{"errorCode":"QUOTA_EXCEEDED"}]}}
            """);
        await Sender().SendAsync(Phone(), Reminder, CancellationToken.None);
        await Sender().SendClaimAsync(DeviceToken, new PushClaim(Guid.NewGuid(), "the-secret"));
        _google.ThrowOnSend = new HttpRequestException($"could not reach {DeviceToken}");
        await Sender().SendAsync(Phone(), Reminder, CancellationToken.None);

        Assert.Equal(3, _log.Lines.Count);
        Assert.Contains("429 (QUOTA_EXCEEDED)", _log.Lines[0]);
        Assert.DoesNotContain(DeviceToken, _log.All);
        Assert.DoesNotContain("over quota", _log.All);
        Assert.DoesNotContain("the-secret", _log.All);
        Assert.DoesNotContain("access-1", _log.All);
    }

    [Theory]
    [InlineData("""{"error":{"status":"UNAVAILABLE"}}""", "UNAVAILABLE")]
    [InlineData("{\"error\":{\"status\":\"Not a code\\nbut a line of its own\"}}", "no code")]
    [InlineData("""{"error":"oops"}""", "no code")]
    [InlineData("<html>Bad gateway</html>", "no code")]
    [InlineData("", "no code")]
    public void Only_a_real_code_is_taken_from_the_answer(string answer, string code) => Assert.Equal(code, FcmPushSender.ErrorCode(answer));

    private FcmPushSender Sender(string? serviceAccount = null, bool configured = true)
    {
        serviceAccount ??= configured
            ? JsonSerializer.Serialize(new
            {
                project_id = "canliskor-test",
                client_email = "push@canliskor-test.iam.gserviceaccount.com",
                private_key = _key.ExportPkcs8PrivateKeyPem(),
            })
            : null;

        var tokens = new FirebaseAccessTokens(
            new SingleClientFactory(_google),
            Options.Create(new FirebaseOptions { ServiceAccount = serviceAccount }),
            TimeProvider.System,
            NullLogger<FirebaseAccessTokens>.Instance);
        return new FcmPushSender(new HttpClient(_google, disposeHandler: false), tokens, _log);
    }

    private static PushSubscriber Phone() =>
        new(DeviceToken, "", "", "en", new HashSet<string>(), new HashSet<string>(), true, true, PushChannel.Fcm);

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>Stands in for both of Google's servers: the one handing out access tokens and Firebase itself.</summary>
    private sealed class FakeGoogle : HttpMessageHandler
    {
        public List<string> Assertions { get; } = [];

        public List<(string Url, string Authorization, JsonElement Body)> Sends { get; } = [];

        public (HttpStatusCode Status, string Body) SendAnswer { get; set; } = (HttpStatusCode.OK, """{"name":"projects/canliskor-test/messages/1"}""");

        public Exception? ThrowOnSend { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
            {
                var form = body.Split('&').Select(pair => pair.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
                Assertions.Add(form["assertion"]);
                return Json(HttpStatusCode.OK, $$"""{"access_token":"access-{{Assertions.Count}}","expires_in":3600}""");
            }

            if (ThrowOnSend is not null)
            {
                throw ThrowOnSend;
            }

            Sends.Add((request.RequestUri.ToString(), request.Headers.Authorization!.ToString(), JsonDocument.Parse(body).RootElement));
            return Json(SendAnswer.Status, SendAnswer.Body);
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
