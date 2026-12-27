using CanliSkor.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace CanliSkor.Infrastructure.Email;

/// <summary>
/// While developing: the mail is written to the console, link and all, and nothing is sent. Never registered in
/// production, where a link in the log would open somebody's account to whoever reads it.
/// </summary>
internal sealed partial class ConsoleEmailSender(ILogger<ConsoleEmailSender> logger) : IEmailSender
{
    public bool IsConfigured => true;

    public Task<EmailOutcome> SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        LogMail(message.To, message.Subject, message.Text);
        return Task.FromResult(EmailOutcome.Sent);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A mail that would be sent to {To}: {Subject}\n{Text}")]
    private partial void LogMail(string to, string subject, string text);
}

/// <summary>In production without a mail service: nobody can open an account, and the page says so.</summary>
internal sealed class NoEmailSender : IEmailSender
{
    public bool IsConfigured => false;

    public Task<EmailOutcome> SendAsync(EmailMessage message, CancellationToken cancellationToken = default) => Task.FromResult(EmailOutcome.Refused);
}
