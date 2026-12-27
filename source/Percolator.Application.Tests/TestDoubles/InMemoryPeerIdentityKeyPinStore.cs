using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryPeerIdentityKeyPinStore : IPeerIdentityKeyPinStore
{
    private readonly Dictionary<(PublicIdentityId Owner, PublicIdentityId Peer), PeerIdentityKeyPinRecord> _pins = new();

    public Task<IdentityKey?> GetPinnedKeyAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        CancellationToken ct = default)
    {
        return Task.FromResult(_pins.TryGetValue((localOwnerId, peerId), out var existing) ? existing.IdentityPublicKey : null);
    }

    public Task<PeerIdentityKeyPinRecord?> GetPinRecordAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        CancellationToken ct = default)
    {
        return Task.FromResult(_pins.TryGetValue((localOwnerId, peerId), out var existing) ? existing : null);
    }

    public Task<IdentityPinOutcome> VerifyOrPinAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey observedKey,
        DateTimeOffset observedAtUtc,
        IdentityTrustDirection direction = IdentityTrustDirection.Sending,
        CancellationToken ct = default)
    {
        if (!_pins.TryGetValue((localOwnerId, peerId), out var existing))
        {
            _pins[(localOwnerId, peerId)] = new PeerIdentityKeyPinRecord(
                localOwnerId, peerId, observedKey, observedAtUtc,
                IdentityVerificationStatus.Default, NeedsApproval: false, VerifiedAtUtc: null);
            return Task.FromResult(IdentityPinOutcome.PinnedFirstUse);
        }

        var matches = existing.IdentityPublicKey.Equals(observedKey);

        if (direction == IdentityTrustDirection.Receiving)
        {
            if (matches)
            {
                return Task.FromResult(IdentityPinOutcome.MatchedExisting);
            }

            _pins[(localOwnerId, peerId)] = existing with
            {
                IdentityPublicKey = observedKey,
                PinnedAtUtc = observedAtUtc,
                VerificationStatus = IdentityVerificationStatus.Unverified,
                NeedsApproval = true,
                VerifiedAtUtc = null
            };
            return Task.FromResult(IdentityPinOutcome.KeyRotatedNeedsApproval);
        }

        if (matches && !existing.NeedsApproval && existing.VerificationStatus != IdentityVerificationStatus.Unverified)
        {
            return Task.FromResult(IdentityPinOutcome.MatchedExisting);
        }

        return Task.FromResult(IdentityPinOutcome.KeyMismatch);
    }

    public Task<DomainResult> AcknowledgeKeyChangeAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey expectedKey,
        DateTimeOffset timestampUtc,
        CancellationToken ct = default)
    {
        if (!_pins.TryGetValue((localOwnerId, peerId), out var existing) || !existing.IdentityPublicKey.Equals(expectedKey))
        {
            return Task.FromResult(DomainResult.Failure(new DomainError("KEY_MISMATCH", "Stored pin does not match the expected key.")));
        }

        _pins[(localOwnerId, peerId)] = existing with
        {
            VerificationStatus = IdentityVerificationStatus.Default,
            NeedsApproval = false,
            PinnedAtUtc = timestampUtc
        };
        return Task.FromResult(DomainResult.Success());
    }

    public Task<DomainResult> SetVerificationStatusAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey expectedKey,
        IdentityVerificationStatus status,
        DateTimeOffset timestampUtc,
        CancellationToken ct = default)
    {
        if (!_pins.TryGetValue((localOwnerId, peerId), out var existing) || !existing.IdentityPublicKey.Equals(expectedKey))
        {
            return Task.FromResult(DomainResult.Failure(new DomainError("KEY_MISMATCH", "Stored pin does not match the expected key.")));
        }

        _pins[(localOwnerId, peerId)] = existing with
        {
            VerificationStatus = status,
            NeedsApproval = status == IdentityVerificationStatus.Verified ? false : existing.NeedsApproval,
            VerifiedAtUtc = status == IdentityVerificationStatus.Verified ? timestampUtc
                : status == IdentityVerificationStatus.Unverified ? null
                : existing.VerifiedAtUtc
        };
        return Task.FromResult(DomainResult.Success());
    }
}
