namespace Percolator.Infrastructure.Security;

using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Common;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Entities;
using Signal.Interop;

/// <summary>
/// Relay-host service enforcing the ACI proof-of-possession binding for credential issuance.
/// Maintains blind trust-on-first-use pins (ACI → Ed25519 identity key) that are completely
/// independent of mailbox routing tokens: first-time issuance requires the presented identity
/// key to be hosted in a pre-key bundle on this relay, then pins it; subsequent issuance for
/// the same ACI must present a signature verifying under the pinned key. ACIs whose pinned key
/// does not match are rejected.
/// </summary>
public sealed class RelayAciIdentityKeyPinStore
{
    private readonly IDbContextFactory<PercolatorDbContext> _contextFactory;

    public RelayAciIdentityKeyPinStore(IDbContextFactory<PercolatorDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    /// <summary>
    /// Verifies the proof-of-possession signature for the claimed ACI. On first sight of an
    /// ACI, the presented key must be hosted in any pre-key bundle on this relay; the key is
    /// then pinned. On subsequent sightings, the signature must verify under the pinned key.
    /// </summary>
    public async Task<DomainResult> VerifyProofOfPossessionAsync(
        ReadOnlyMemory<byte> aciBytes16,
        ReadOnlyMemory<byte> identityKey32,
        ReadOnlyMemory<byte> signature64,
        ulong redemptionTimeEpochSeconds,
        CancellationToken ct = default)
    {
        if (aciBytes16.Length != 16 || identityKey32.Length != 32 || signature64.Length != 64)
        {
            return DomainResult.Failure(new DomainError("POP_MALFORMED", "Malformed proof-of-possession material."));
        }

        // Signable payload: "Percolator.IssueAuthCredential" || ownerIdentityId(16) || redemptionTime(8, big-endian)
        var prefix = "Percolator.IssueAuthCredential"u8;
        var payload = new byte[prefix.Length + 16 + 8];
        prefix.CopyTo(payload);
        aciBytes16.Span.CopyTo(payload.AsSpan(prefix.Length, 16));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(
            payload.AsSpan(prefix.Length + 16, 8), redemptionTimeEpochSeconds);

        bool signatureValid;
        try
        {
            signatureValid = SignalCrypto.Ed25519Verify(identityKey32.Span, payload, signature64.Span);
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

        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var aciBytes = aciBytes16.ToArray();
        var keyBytes = identityKey32.ToArray();

        var pin = await db.RelayAciIdentityKeyPins
            .FirstOrDefaultAsync(p => p.Aci == aciBytes, ct)
            .ConfigureAwait(false);

        if (pin != null)
        {
            if (!CryptographicOperations.FixedTimeEquals(pin.IdentityKey, keyBytes))
            {
                return DomainResult.Failure(new DomainError(
                    "ACI_KEY_MISMATCH", "The presented identity key does not match the pinned key for this ACI."));
            }

            return DomainResult.Success();
        }

        // First sight of this ACI: the presented key must be hosted in a pre-key bundle on
        // this relay (proves the claimaint operates a hosted identity) before it is pinned.
        var hosted = await db.RelayPreKeys
            .AsNoTracking()
            .AnyAsync(p => p.IdentityKey == keyBytes, ct)
            .ConfigureAwait(false);

        if (!hosted)
        {
            return DomainResult.Failure(new DomainError(
                "UNKNOWN_ACI", "The presented identity key is not hosted on this relay."));
        }

        await db.RelayAciIdentityKeyPins.AddAsync(new RelayAciIdentityKeyPinEntity
        {
            Aci = aciBytes,
            IdentityKey = keyBytes,
            PinnedAtUtc = DateTimeOffset.UtcNow
        }, ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        return DomainResult.Success();
    }
}
