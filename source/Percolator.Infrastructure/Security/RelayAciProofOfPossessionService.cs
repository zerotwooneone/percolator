namespace Percolator.Infrastructure.Security;

using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Signal.Interop;

/// <summary>
/// Relay-host service enforcing the ACI proof-of-possession binding for credential issuance.
/// Maintains blind trust-on-first-use pins (ACI → Ed25519 identity key) that are completely
/// independent of mailbox routing tokens: first-time issuance requires the presented identity
/// key to be hosted in a pre-key bundle on this relay, then pins it; subsequent issuance for
/// the same ACI must present a signature verifying under the pinned key. ACIs whose pinned key
/// does not match are rejected.
/// </summary>
public sealed class RelayAciProofOfPossessionService
{
    private readonly IRelayAciIdentityKeyPinRepository _pinRepository;
    private readonly IRelayPreKeyRepository _preKeyRepository;
    private readonly TimeProvider _timeProvider;

    public RelayAciProofOfPossessionService(
        IRelayAciIdentityKeyPinRepository pinRepository,
        IRelayPreKeyRepository preKeyRepository,
        TimeProvider timeProvider)
    {
        _pinRepository = pinRepository ?? throw new ArgumentNullException(nameof(pinRepository));
        _preKeyRepository = preKeyRepository ?? throw new ArgumentNullException(nameof(preKeyRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>
    /// Verifies the proof-of-possession signature for the claimed ACI. On first sight of an
    /// ACI, the presented key must be hosted in any pre-key bundle on this relay; the key is
    /// then pinned. On subsequent sightings, the signature must verify under the pinned key.
    /// </summary>
    public async Task<DomainResult> VerifyProofOfPossessionAsync(
        PublicIdentityId aci,
        IdentityKey identityKey,
        DeviceLinkProof proofOfPossession,
        ulong redemptionTimeEpochSeconds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identityKey);
        ArgumentNullException.ThrowIfNull(proofOfPossession);

        // Signable payload: "Percolator.IssueAuthCredential" || aci(16) || redemptionTime(8, big-endian)
        var prefix = "Percolator.IssueAuthCredential"u8;
        var payload = new byte[prefix.Length + 16 + 8];
        prefix.CopyTo(payload);
        aci.ToByteArray().CopyTo(payload.AsSpan(prefix.Length, 16));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(
            payload.AsSpan(prefix.Length + 16, 8), redemptionTimeEpochSeconds);

        bool signatureValid;
        try
        {
            signatureValid = SignalCrypto.Ed25519Verify(identityKey.Span, payload, proofOfPossession.Span);
        }
        catch (ArgumentException)
        {
            return DomainResult.Failure(new DomainError("POP_MALFORMED", "Malformed proof-of-possession material."));
        }

        if (!signatureValid)
        {
            return DomainResult.Failure(new DomainError(
                "POP_SIGNATURE_INVALID", "The proof-of-possession signature does not verify."));
        }

        var pinned = await _pinRepository.GetPinnedKeyAsync(aci, ct).ConfigureAwait(false);
        if (pinned is not null)
        {
            return CryptographicOperations.FixedTimeEquals(pinned.Span, identityKey.Span)
                ? DomainResult.Success()
                : DomainResult.Failure(new DomainError(
                    "ACI_KEY_MISMATCH", "The presented identity key does not match the pinned key for this ACI."));
        }

        // First sight of this ACI: the presented key must be hosted in a pre-key bundle on
        // this relay (proves the claimant operates a hosted identity) before it is pinned.
        var hosted = await _preKeyRepository.IsIdentityKeyHostedAsync(identityKey, ct).ConfigureAwait(false);
        if (!hosted)
        {
            return DomainResult.Failure(new DomainError(
                "UNKNOWN_ACI", "The presented identity key is not hosted on this relay."));
        }

        var won = await _pinRepository.TryPinAsync(aci, identityKey, _timeProvider.GetUtcNow(), ct).ConfigureAwait(false);
        if (won)
        {
            return DomainResult.Success();
        }

        // Lost the first-sight race: the winning requester pinned a key first — this key
        // is only accepted when it matches the winner's pin.
        var winner = await _pinRepository.GetPinnedKeyAsync(aci, ct).ConfigureAwait(false);
        return winner is not null && CryptographicOperations.FixedTimeEquals(winner.Span, identityKey.Span)
            ? DomainResult.Success()
            : DomainResult.Failure(new DomainError(
                "ACI_KEY_MISMATCH", "The presented identity key does not match the pinned key for this ACI."));
    }
}
