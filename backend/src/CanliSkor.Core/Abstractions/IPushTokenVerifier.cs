using CanliSkor.Core.Notifications;

namespace CanliSkor.Core.Abstractions;

/// <summary>
/// Hands a new registration to the phone behind a Firebase token, and to nobody else: only the app on that phone
/// receives the message, so whoever comes back with the secret from it is the owner of the token.
/// </summary>
public interface IPushTokenVerifier
{
    /// <summary>Sends <paramref name="claim"/> as a silent message. Never throws for a delivery problem.</summary>
    Task<PushOutcome> SendClaimAsync(string token, PushClaim claim, CancellationToken cancellationToken = default);
}

/// <param name="Id">The subscription the phone gets.</param>
/// <param name="Secret">What proves it is the phone's; kept here only as a hash.</param>
public sealed record PushClaim(Guid Id, string Secret);
