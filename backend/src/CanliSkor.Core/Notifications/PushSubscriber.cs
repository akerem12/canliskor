using System.Buffers;
using System.Buffers.Text;
using CanliSkor.Core.Domain;

namespace CanliSkor.Core.Notifications;

/// <summary>
/// A browser, or a phone with the Android app, that asked for match notifications: where to send them and what
/// about. The browser sends all of it again whenever the site is opened; in between it is kept in the store.
/// </summary>
/// <param name="Endpoint">
/// What identifies the subscriber and where it is reached: for a browser the push service's address for it, for
/// the Android app its Firebase registration token.
/// </param>
/// <param name="P256dh">The browser's public key, base64url. Empty for the app.</param>
/// <param name="Auth">The browser's authentication secret, base64url. Empty for the app.</param>
/// <param name="Language">"tr" or "en": the language of the notifications' text.</param>
/// <param name="TeamIds">Favourite teams: every match of theirs counts.</param>
/// <param name="MatchIds">Single matches picked with the bell, whoever plays.</param>
/// <param name="DeviceId">
/// A random id the browser or app made up for itself and keeps. Its push address can change (a new subscription),
/// the device id doesn't: one device is one subscriber, told everything once. Null for one registered before
/// devices sent it.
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

    /// <summary>The muted matches; empty, never null.</summary>
    public IReadOnlySet<string> Muted => MutedMatchIds ?? NoMatches;

    // Chrome and its relatives, Firefox, Edge, Safari. Nothing else is ever sent a request by us.
    private static readonly string[] PushHosts =
    [
        "fcm.googleapis.com", "android.googleapis.com", ".push.services.mozilla.com", ".notify.windows.com", ".push.apple.com",
    ];

    /// <summary>
    /// Who a notification is sent to, to send it only once: the device, so a phone that subscribed anew in the middle
    /// of a match isn't told its half time again at its new address.
    /// </summary>
    public string Recipient => DeviceId ?? Endpoint;

    /// <summary>The same in every field. The record's own equality compares the two sets by reference.</summary>
    public bool SameAs(PushSubscriber other) =>
        Endpoint == other.Endpoint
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

    /// <summary>
    /// True for what a Firebase registration token looks like: a long run of letters, digits and "-_:". It is
    /// only ever sent to Firebase as data, so the shape is all that is checked.
    /// </summary>
    /// <summary>What a device id looks like: a UUID, or anything else of 8 to 64 letters, digits and dashes.</summary>
    public static bool IsDeviceId(string? id) =>
        id is { Length: >= 8 and <= 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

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
        && PushHosts.Any(host => host.StartsWith('.')
            ? uri.Host.Length > host.Length && uri.Host.EndsWith(host, StringComparison.OrdinalIgnoreCase)
            : uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase));

    /// <summary>True if <paramref name="value"/> is valid base64url (or standard base64) decoding to the expected Web Push key shape.</summary>
    public static bool IsValidPushKey(string? value, int expectedBytes, byte? requiredFirstByte = null)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 256)
        {
            return false;
        }

        // Browsers send base64url without padding, though some older clients include '=' or standard '+/' characters.
        var normalized = value.Replace('+', '-').Replace('/', '_').TrimEnd('=');
        Span<byte> buffer = stackalloc byte[expectedBytes + 4];
        if (Base64Url.DecodeFromChars(normalized, buffer, out _, out var written) != OperationStatus.Done || written != expectedBytes)
        {
            return false;
        }

        return requiredFirstByte is null || buffer[0] == requiredFirstByte.Value;
    }
}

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
