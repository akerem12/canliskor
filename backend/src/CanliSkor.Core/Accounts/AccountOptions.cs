using System.ComponentModel.DataAnnotations;
using CanliSkor.Core.Notifications;

namespace CanliSkor.Core.Accounts;

/// <summary>
/// Times and limits of the accounts; every one can be changed from outside, e.g. <c>Accounts__SessionIdle=12:00:00</c>.
/// </summary>
public sealed class AccountOptions
{
    public const string SectionName = "Accounts";

    /// <summary>Where the links in mails lead. On Render the site's own address, unless this says otherwise.</summary>
    public string? SiteUrl { get; set; }

    /// <summary>Whom to write to about one's data; shown in the privacy notice.</summary>
    [EmailAddressAttribute]
    public string? ContactEmail { get; set; }

    // Sessions

    /// <summary>Without "remember me" a session ends after this long without a visit...</summary>
    [Range(typeof(TimeSpan), "00:05:00", "30.00:00:00")]
    public TimeSpan SessionIdle { get; set; } = TimeSpan.FromHours(24);

    /// <summary>...and in any case after this long.</summary>
    [Range(typeof(TimeSpan), "00:05:00", "90.00:00:00")]
    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromDays(7);

    [Range(typeof(TimeSpan), "00:05:00", "180.00:00:00")]
    public TimeSpan RememberedLifetime { get; set; } = TimeSpan.FromDays(30);

    /// <summary>One more signs the oldest out.</summary>
    [Range(1, 200)]
    public int MaxSessions { get; set; } = 20;

    // Mails

    [Range(typeof(TimeSpan), "00:05:00", "7.00:00:00")]
    public TimeSpan VerifyLinkLifetime { get; set; } = TimeSpan.FromHours(24);

    [Range(typeof(TimeSpan), "00:05:00", "1.00:00:00")]
    public TimeSpan ResetLinkLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Between two mails of one kind to the same address.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "1.00:00:00")]
    public TimeSpan MailCooldown { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>To one address within 24 hours, so nobody's mailbox can be filled through us.</summary>
    [Range(1, 100)]
    public int MailsPerAccountPerDay { get; set; } = 5;

    /// <summary>To everybody within 24 hours. Below what the mail service's free plan allows.</summary>
    [Range(1, 100_000)]
    public int MailsPerDay { get; set; } = 80;

    // Passwords (Argon2id)

    [Range(19_456, 262_144)]
    public int PasswordMemoryKiB { get; set; } = 19_456;

    [Range(2, 20)]
    public int PasswordIterations { get; set; } = 2;

    /// <summary>How many passwords are worked on at once; each takes the memory above and all of the CPU there is.</summary>
    [Range(1, 16)]
    public int PasswordConcurrency { get; set; } = 1;

    /// <summary>How many may wait for their turn before the next is told to come back later.</summary>
    [Range(0, 200)]
    public int PasswordQueue { get; set; } = 10;

    // What one account may keep

    [Range(1, 2000)]
    public int MaxFavoriteTeams { get; set; } = 200;

    [Range(1, 2000)]
    public int MaxFavoritePlayers { get; set; } = PushSubscriber.MaxPlayers;

    [Range(1, 500)]
    public int MaxFavoriteLeagues { get; set; } = 50;

    [Range(1, 2000)]
    public int MaxMatches { get; set; } = 200;

    // How long things are kept

    /// <summary>Sessions and links that are over.</summary>
    [Range(typeof(TimeSpan), "1.00:00:00", "365.00:00:00")]
    public TimeSpan KeepEnded { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Accounts whose address nobody has confirmed.</summary>
    [Range(typeof(TimeSpan), "1.00:00:00", "365.00:00:00")]
    public TimeSpan KeepUnverified { get; set; } = TimeSpan.FromDays(7);

    /// <summary>A match picked or muted, after its kickoff. The page forgets it after as long.</summary>
    [Range(typeof(TimeSpan), "1.00:00:00", "365.00:00:00")]
    public TimeSpan KeepMatches { get; set; } = TimeSpan.FromHours(24);

    /// <summary>A browser or phone that is notified but hasn't opened the site.</summary>
    [Range(typeof(TimeSpan), "30.00:00:00", "3650.00:00:00")]
    public TimeSpan KeepSilentDevices { get; set; } = TimeSpan.FromDays(365);
}
