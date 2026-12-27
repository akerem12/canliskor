using System.Net;
using System.Net.Http.Json;
using CanliSkor.Core.Accounts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CanliSkor.Infrastructure.Email;

/// <summary>Hands a mail to Brevo or Resend. The log gets the status and nothing else: no address, no text, no link.</summary>
internal sealed partial class HttpEmailSender(IHttpClientFactory httpClientFactory, IOptions<EmailOptions> options, ILogger<HttpEmailSender> logger) : IEmailSender
{
    public const string HttpClientName = "Email";

    public bool IsConfigured => true;

    public async Task<EmailOutcome> SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        using var request = Write(message, options.Value);
        try
        {
            using var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return EmailOutcome.Sent;
            }

            LogStatus((int)response.StatusCode);
            return response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError
                ? EmailOutcome.Failed
                : EmailOutcome.Refused;
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            LogUnreachable(ex.GetType().Name);
            return EmailOutcome.Failed;
        }
    }

    private static HttpRequestMessage Write(EmailMessage message, EmailOptions options)
    {
        if (options.Provider!.Equals("resend", StringComparison.OrdinalIgnoreCase))
        {
            var resend = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails")
            {
                Content = JsonContent.Create(new
                {
                    from = $"{options.FromName} <{options.From}>",
                    to = new[] { message.To },
                    subject = message.Subject,
                    text = message.Text,
                    html = message.Html,
                }),
            };
            resend.Headers.Add("Authorization", $"Bearer {options.ApiKey!.Trim()}");
            return resend;
        }

        var brevo = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email")
        {
            Content = JsonContent.Create(new
            {
                sender = new { name = options.FromName, email = options.From },
                to = new[] { new { email = message.To } },
                subject = message.Subject,
                textContent = message.Text,
                htmlContent = message.Html,
            }),
        };
        brevo.Headers.Add("api-key", options.ApiKey!.Trim());
        return brevo;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The mail service answered {Status}")]
    private partial void LogStatus(int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The mail service couldn't be reached ({Problem})")]
    private partial void LogUnreachable(string problem);
}
