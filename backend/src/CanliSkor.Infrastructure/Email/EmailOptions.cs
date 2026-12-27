namespace CanliSkor.Infrastructure.Email;

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>"brevo" or "resend". Render's free plan lets no SMTP out, so both are asked over https.</summary>
    public string? Provider { get; set; }

    public string? ApiKey { get; set; }

    /// <summary>The sender, which the mail service has to know: a confirmed address (Brevo) or one of a confirmed domain.</summary>
    public string? From { get; set; }

    public string FromName { get; set; } = "CanlıSkor";

    public bool IsComplete => Provider?.ToLowerInvariant() is "brevo" or "resend" && !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(From);
}
