using System.Net;
using System.Text.Json;
using CanliSkor.Core.Accounts;
using CanliSkor.Core.Abstractions;
using CanliSkor.Infrastructure.Email;
using CanliSkor.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CanliSkor.Infrastructure.Tests.Accounts;

public class EmailSenderTests
{
    private static readonly EmailMessage Mail = new("ada@example.org", "Merhaba ş", "link: https://scores.test/#token=secret", "<p>link</p>");

    [Fact]
    public async Task Brevo_gets_it_the_way_it_wants_it()
    {
        var service = new Service(HttpStatusCode.Created);

        Assert.Equal(EmailOutcome.Sent, await Sender(service, "brevo").SendAsync(Mail));

        Assert.Equal("https://api.brevo.com/v3/smtp/email", service.Url);
        Assert.Equal("the-key", Assert.Single(service.Headers!.GetValues("api-key")));
        Assert.Equal("scores@example.org", service.Body.GetProperty("sender").GetProperty("email").GetString());
        Assert.Equal("ada@example.org", service.Body.GetProperty("to")[0].GetProperty("email").GetString());
        Assert.Equal((Mail.Subject, Mail.Text, Mail.Html),
            (Text(service.Body, "subject"), Text(service.Body, "textContent"), Text(service.Body, "htmlContent")));
    }

    [Fact]
    public async Task Resend_gets_it_the_way_it_wants_it()
    {
        var service = new Service(HttpStatusCode.OK);

        Assert.Equal(EmailOutcome.Sent, await Sender(service, "Resend").SendAsync(Mail));

        Assert.Equal("https://api.resend.com/emails", service.Url);
        Assert.Equal("Bearer the-key", service.Headers!.Authorization!.ToString());
        Assert.Equal("CanlıSkor <scores@example.org>", Text(service.Body, "from"));
        Assert.Equal("ada@example.org", service.Body.GetProperty("to")[0].GetString());
        Assert.Equal((Mail.Subject, Mail.Text, Mail.Html), (Text(service.Body, "subject"), Text(service.Body, "text"), Text(service.Body, "html")));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, EmailOutcome.Failed)]
    [InlineData(HttpStatusCode.ServiceUnavailable, EmailOutcome.Failed)]
    [InlineData(HttpStatusCode.BadRequest, EmailOutcome.Refused)]
    [InlineData(HttpStatusCode.Unauthorized, EmailOutcome.Refused)]
    [InlineData(null, EmailOutcome.Failed)]
    public async Task It_knows_what_is_worth_another_try_and_logs_nothing_about_the_mail(HttpStatusCode? status, EmailOutcome outcome)
    {
        var log = new RecordingLogger<HttpEmailSender>();

        Assert.Equal(outcome, await Sender(new Service(status), "brevo", log).SendAsync(Mail));

        Assert.Single(log.Lines);
        foreach (var secret in new[] { "ada", "example.org", "secret", "the-key" })
        {
            Assert.DoesNotContain(secret, log.All, StringComparison.Ordinal);
        }
    }

    /// <summary>A link in production's log would open somebody's account to whoever reads it.</summary>
    [Theory]
    [InlineData(true, null, typeof(NoEmailSender))]
    [InlineData(true, "a-key", typeof(HttpEmailSender))]
    [InlineData(false, null, typeof(ConsoleEmailSender))]
    [InlineData(false, "a-key", typeof(HttpEmailSender))]
    public void Mails_are_written_to_the_log_only_while_developing(bool isProduction, string? key, Type expected)
    {
        using var services = Services(isProduction, new() { ["Encryption:Key"] = new string('k', 32), ["Email:Provider"] = "brevo", ["Email:ApiKey"] = key, ["Email:From"] = "scores@example.org" });

        Assert.IsType(expected, services.GetRequiredService<IEmailSender>());
    }

    [Fact]
    public void Accounts_need_a_database_and_a_key()
    {
        using var without = Services(true, new() { ["DATABASE_URL"] = null });
        Assert.Null(without.GetService<IAccountStore>());
        Assert.False(without.GetRequiredService<IPushSubscriberStore>().IsPersistent);

        using var plain = Services(true, []);
        Assert.IsType<PostgresPushSubscriberStore>(plain.GetRequiredService<IPushSubscriberStore>());
        Assert.Null(plain.GetService<IAccountStore>());
        using var encrypted = Services(true, new() { ["Encryption:Key"] = new string('k', 32) });
        Assert.IsType<EncryptedPushSubscriberStore>(encrypted.GetRequiredService<IPushSubscriberStore>());
        Assert.NotNull(encrypted.GetService<IAccountStore>());
        Assert.Throws<FormatException>(() => Services(true, new() { ["Encryption:Key"] = "short" }));
    }

    private static ServiceProvider Services(bool isProduction, Dictionary<string, string?> settings)
    {
        settings.TryAdd("DATABASE_URL", "postgresql://user:pass@db.example.org/x");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection().AddSingleton<IConfiguration>(configuration).AddLogging().AddMemoryCache();
        services.AddInfrastructure(configuration, isProduction);
        return services.BuildServiceProvider();
    }

    private static string? Text(JsonElement body, string name) => body.GetProperty(name).GetString();

    private static HttpEmailSender Sender(Service service, string provider, RecordingLogger<HttpEmailSender>? log = null) => new(
        service,
        Options.Create(new EmailOptions { Provider = provider, ApiKey = " the-key ", From = "scores@example.org" }),
        log ?? new());

    private sealed class Service(HttpStatusCode? status) : HttpMessageHandler, IHttpClientFactory
    {
        public string? Url { get; private set; }

        public System.Net.Http.Headers.HttpRequestHeaders? Headers { get; private set; }

        public JsonElement Body { get; private set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            (Url, Headers) = (request.RequestUri!.ToString(), request.Headers);
            Body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(cancellationToken));
            return status is { } code
                ? new HttpResponseMessage(code) { Content = new StringContent("""{"message":"ada@example.org is not known"}""") }
                : throw new HttpRequestException("Connection refused (ada@example.org)");
        }
    }
}
