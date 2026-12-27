using CanliSkor.Core.Accounts;

namespace CanliSkor.Api.Workers;

/// <summary>Sends what is in the outbox, one mail after the other, and tries again if the mail service is away.</summary>
internal sealed partial class EmailWorker(EmailOutbox outbox, IEmailSender sender, TimeProvider timeProvider, ILogger<EmailWorker> logger) : BackgroundService
{
    private static readonly TimeSpan[] Pauses = [TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(15)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var mail in outbox.ReadAllAsync(stoppingToken))
        {
            try
            {
                if (!await SendAsync(mail, stoppingToken))
                {
                    LogGivenUp();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Whatever it was, the mails behind it still have to go. Its message could name the address.
                LogBroken(ex.GetType().Name);
            }
        }
    }

    private async Task<bool> SendAsync(EmailMessage mail, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var outcome = await sender.SendAsync(mail, cancellationToken);
            if (outcome != EmailOutcome.Failed || attempt == Pauses.Length)
            {
                return outcome == EmailOutcome.Sent;
            }

            await Task.Delay(Pauses[attempt], timeProvider, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A mail couldn't be sent and is given up on; whoever waits for it can ask for another")]
    private partial void LogGivenUp();

    [LoggerMessage(Level = LogLevel.Error, Message = "Sending a mail failed: {Problem}")]
    private partial void LogBroken(string problem);
}
