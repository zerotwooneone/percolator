using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Ports;

/// <summary>
/// Scoped query port for peer avatars — touches <c>IBlobStorageService</c> (Scoped) and the
/// relay directory, so it cannot share the singleton lifetime of
/// <see cref="IPeerProfileQueryService"/>.
/// </summary>
public interface IPeerAvatarQueryService
{
    Task<AvatarPng?> GetAvatarAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default);

    /// <summary>
    /// Reports whether the peer's avatar points at an endpoint the owner is not linked to
    /// and has not yet been fetched — i.e. whether downloading it needs explicit user
    /// consent ([HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK]).
    /// </summary>
    Task<AvatarConsentStatus> CheckUntrustedAvatarStatusAsync(
        PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default);
}

/// <summary>
/// Consent decision for fetching a peer avatar from an endpoint the owner is not linked to.
/// </summary>
public sealed record AvatarConsentStatus(bool RequiresConsent, Uri? UntrustedEndpointUri)
{
    public static readonly AvatarConsentStatus NotRequired = new(false, null);
}
