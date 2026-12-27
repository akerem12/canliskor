using System.Threading.Channels;

namespace CanliSkor.Core.Accounts;

public sealed record EmailMessage(string To, string Subject, string Text, string Html);

/// <summary>Whatever brings a mail to its address: a mail service in production, the log while developing.</summary>
public interface IEmailSender
{
    /// <summary>False if nobody has set up a mail service: then nothing may depend on a mail arriving.</summary>
    bool IsConfigured { get; }

    Task<EmailOutcome> SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}

public enum EmailOutcome
{
    Sent,

    /// <summary>Didn't work this time; worth another try.</summary>
    Failed,

    /// <summary>The service won't take it, however often it is tried.</summary>
    Refused,
}

/// <summary>
/// Mails on their way out. The answer to a request doesn't wait for the mail service, which is quicker and keeps the
/// time it takes from telling whether there was somebody to write to. What is in here when the server stops is lost;
/// every page that waits for a mail offers to send it again.
/// </summary>
public sealed class EmailOutbox
{
    private readonly Channel<EmailMessage> _mails = Channel.CreateBounded<EmailMessage>(new BoundedChannelOptions(200) { SingleReader = true });

    /// <returns>False if there is no room.</returns>
    public bool Post(EmailMessage message) => _mails.Writer.TryWrite(message);

    public IAsyncEnumerable<EmailMessage> ReadAllAsync(CancellationToken cancellationToken) => _mails.Reader.ReadAllAsync(cancellationToken);
}
