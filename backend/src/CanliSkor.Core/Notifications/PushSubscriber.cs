using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// A browser, or a phone with the Android app, that asked for match notifications: where to send them and what
/// about. The browser sends all of it again whenever the site is opened; in between it is kept in the store.
/// </summary>
/// <param name="Endpoint">
/// Where the subscriber is reached: for a browser the push service's address for it, for the Android app its
/// Firebase registration token.
/// </param>
/// <param name="P256dh">The browser's public key, base64url. Empty for the app.</param>
/// <param name="Auth">The browser's authentication secret, base64url. Empty for the app.</param>
/// <param name="Language">"tr" or "en": the language of the notifications' text.</param>
/// <param name="TeamIds">Favourite teams: every match of theirs counts.</param>
/// <param name="MatchIds">Single matches picked with the bell, whoever plays.</param>
/// <param name="DeviceId">
/// A random id the browser or app made up for itself and keeps. Only a label: anyone could send it, so nothing is
/// ever decided by it. Null for one registered before devices sent it.
/// </param>
/// <param name="MutedMatchIds">
/// Matches of a favourite team the subscriber muted with the bell: nothing about them is sent, while the team stays
/// a favourite for its other matches. Null is none.
/// </param>
public sealed record PushSubscriber(
    string Endpoint,
    string P256dh,
    string Auth,
    string Language,
    IReadOnlySet<string> TeamIds,
    IReadOnlySet<string> MatchIds,
    bool KickoffReminder,
    bool LineupAlerts,
    PushChannel Channel = PushChannel.Web,
    string? DeviceId = null,
    IReadOnlySet<string>? MutedMatchIds = null)
{
    private static readonly IReadOnlySet<string> NoMatches = new HashSet<string>();

    /// <summary>What the subscription is called, made up here. It stays the same when the browser gets a new address.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>
    /// The hash of the secret its owner holds (<see cref="Security.OpaqueToken"/>). Null for one from before there
    /// were secrets: it is still notified, and its browser gets a secret on its next visit.
    /// </summary>
    public string? SecretHash { get; init; }

    /// <summary>
    /// When the browser or phone was last here, give or take a week (<see cref="PushSubscriberRegistry"/>). One that
    /// stays away for long is forgotten.
    /// </summary>
    public DateTimeOffset LastSeenAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// The account whose device this is; null for a visitor's without one. Then what it wants to hear about is what the
    /// account has chosen, on whichever device, and not what this one says (<see cref="AccountWishes"/>).
    /// </summary>
    public Guid? AccountId { get; init; }

    /// <summary>The muted matches; empty, never null.</summary>
    public IReadOnlySet<string> Muted => MutedMatchIds ?? NoMatches;

    /// <summary>
    /// The browsers' push services: Chrome and its relatives, Firefox, Edge, Safari. A leading dot stands for every
    /// host below that name. Nothing else is ever sent a request by us.
    /// </summary>
    public static IReadOnlyList<string> PushServiceHosts { get; } =
    [
        "fcm.googleapis.com", "android.googleapis.com", ".push.services.mozilla.com", ".notify.windows.com", ".push.apple.com",
    ];

    /// <summary>The same browser subscription: only the browser itself and this server know its keys.</summary>
    public bool HasSameKeys(PushSubscriber other) =>
        Channel == PushChannel.Web
        && other.Channel == PushChannel.Web
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(NormalizedKey(Auth)), Encoding.UTF8.GetBytes(NormalizedKey(other.Auth)))
        && NormalizedKey(P256dh) == NormalizedKey(other.P256dh);

    /// <summary>The same in every field but the time of the last visit. The record's own equality compares the two sets by reference.</summary>
    public bool SameAs(PushSubscriber other) =>
        Id == other.Id
        && SecretHash == other.SecretHash
        && AccountId == other.AccountId
        && Endpoint == other.Endpoint
        && DeviceId == other.DeviceId
        && Channel == other.Channel
        && P256dh == other.P256dh
        && Auth == other.Auth
        && Language == other.Language
        && KickoffReminder == other.KickoffReminder
        && LineupAlerts == other.LineupAlerts
        && TeamIds.SetEquals(other.TeamIds)
        && MatchIds.SetEquals(other.MatchIds)
        && Muted.SetEquals(other.Muted);

    /// <summary>A match picked with the bell, or one of a favourite team; not one muted.</summary>
    public bool Follows(Match match) =>
        !Muted.Contains(match.Id)
        && (MatchIds.Contains(match.Id) || TeamIds.Contains(match.HomeTeam.Id) || TeamIds.Contains(match.AwayTeam.Id));

    /// <summary>What a device id looks like: a UUID, or anything else of 8 to 64 letters, digits and dashes.</summary>
    public static bool IsDeviceId(string? id) =>
        id is { Length: >= 8 and <= 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// <summary>
    /// True for what a Firebase registration token looks like: a long run of letters, digits and "-_:". It is
    /// only ever sent to Firebase as data, so the shape is all that is checked.
    /// </summary>
    public static bool IsFcmToken(string? token) =>
        token is { Length: >= 32 and <= 4096 } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':');

    /// <summary>
    /// True for an https address of a browser vendor's push service. The endpoint comes from the client and we
    /// send requests to it, so anything else is refused.
    /// </summary>
    public static bool IsPushServiceEndpoint(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && string.IsNullOrEmpty(uri.UserInfo)
        && uri.AbsolutePath.Length > 1
        && PushServiceHosts.Any(host => host.StartsWith('.')
            ? uri.Host.Length > host.Length && uri.Host.EndsWith(host, StringComparison.OrdinalIgnoreCase)
            : uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase));

    /// <summary>True if <paramref name="value"/> is valid base64url (or standard base64) decoding to the expected Web Push key shape.</summary>
    public static bool IsValidPushKey(string? value, int expectedBytes, byte? requiredFirstByte = null)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 256)
        {
            return false;
        }

        var normalized = NormalizedKey(value);
        Span<byte> buffer = stackalloc byte[expectedBytes + 4];
        if (Base64Url.DecodeFromChars(normalized, buffer, out _, out var written) != OperationStatus.Done || written != expectedBytes)
        {
            return false;
        }

        return requiredFirstByte is null || buffer[0] == requiredFirstByte.Value;
    }

    // Browsers send base64url without padding, though some older clients include '=' or standard '+/' characters.
    private static string NormalizedKey(string key) => key.Replace('+', '-').Replace('/', '_').TrimEnd('=');
}

/// <summary>What an account has chosen to be told about, for all of its devices.</summary>
/// <param name="Language">Null if never chosen: each device then keeps its own.</param>
public sealed record AccountWishes(
    IReadOnlySet<string> TeamIds, IReadOnlySet<string> MatchIds, IReadOnlySet<string> MutedMatchIds, string? Language);

/// <summary>How a subscriber is reached.</summary>
public enum PushChannel
{
    /// <summary>A browser, through its vendor's push service (Web Push).</summary>
    Web,

    /// <summary>The Android app, through Firebase Cloud Messaging.</summary>
    Fcm,
}

/// <summary>What a notification shows, and the page a tap on it opens.</summary>
/// <param name="Url">Relative to the site, e.g. "/?league=tur.1&amp;match=401888379".</param>
/// <param name="Tag">Notifications with the same tag replace each other on the device instead of piling up.</param>
/// <param name="TimeToLive">How long the push service keeps trying a device that is offline.</param>
/// <param name="Icon">The crest of the team it is about (an https address); null for the site's own icon.</param>
public sealed record PushNotification(string Title, string Body, string Url, string Tag, TimeSpan TimeToLive, string? Icon = null);

public enum PushOutcome
{
    Sent,

    /// <summary>The browser dropped the subscription (site data cleared, permission taken back): forget it.</summary>
    Gone,

    /// <summary>Didn't get through this time; worth another try.</summary>
    Failed,

    /// <summary>
    /// Handed over, but the push service's answer never came (a timeout, a dropped connection). It has most likely
    /// arrived, so it isn't tried again: a second try would show it twice on a phone that has it already.
    /// </summary>
    Unconfirmed,
}
