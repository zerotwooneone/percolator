using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Ports;

public enum IdentityPinOutcome
{
    PinnedFirstUse = 0,
    MatchedExisting = 1,
    KeyMismatch = 2,
    KeyRotatedNeedsApproval = 3
}

/// <summary>Signal's `IdentityTable.VerifiedStatus` tri-state.</summary>
public enum IdentityVerificationStatus
{
    Default = 0,
    Verified = 1,
    Unverified = 2
}

/// <summary>
/// Signal's `IdentityKeyStore.isTrustedIdentity(address, key, direction)` split:
/// inbound observation may accept a rotated key (flagging it for review) while
/// outbound encryption must halt until the user acknowledges.
/// </summary>
public enum IdentityTrustDirection
{
    Sending = 0,
    Receiving = 1
}

public sealed record PeerIdentityKeyPinRecord(
    PublicIdentityId OwnerIdentityId,
    PublicIdentityId PeerIdentityId,
    IdentityKey IdentityPublicKey,
    DateTimeOffset PinnedAtUtc,
    IdentityVerificationStatus VerificationStatus,
    bool NeedsApproval,
    DateTimeOffset? VerifiedAtUtc);

public interface IPeerIdentityKeyPinStore
{
    Task<IdentityKey?> GetPinnedKeyAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        CancellationToken ct = default);

    Task<PeerIdentityKeyPinRecord?> GetPinRecordAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        CancellationToken ct = default);

    Task<IdentityPinOutcome> VerifyOrPinAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey observedKey,
        DateTimeOffset observedAtUtc,
        IdentityTrustDirection direction = IdentityTrustDirection.Sending,
        CancellationToken ct = default);

    /// <summary>
    /// Acknowledges an observed rotation: verifies the stored key equals
    /// <paramref name="expectedKey"/>, transitions <see cref="IdentityVerificationStatus.Unverified"/>
    /// back to <see cref="IdentityVerificationStatus.Default"/>, and clears
    /// <c>NeedsApproval</c> to unblock outbound sends.
    /// </summary>
    Task<DomainResult> AcknowledgeKeyChangeAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey expectedKey,
        DateTimeOffset timestampUtc,
        CancellationToken ct = default);

    /// <summary>
    /// Sets the explicit verification flag for an out-of-band confirmed peer.
    /// Fails <c>KEY_MISMATCH</c> when no pin exists or the stored key differs
    /// from <paramref name="expectedKey"/>.
    /// </summary>
    Task<DomainResult> SetVerificationStatusAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey expectedKey,
        IdentityVerificationStatus status,
        DateTimeOffset timestampUtc,
        CancellationToken ct = default);
}
