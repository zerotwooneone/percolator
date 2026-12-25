namespace Percolator.Domain.Identities.ValueObjects;

using System;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.Ports;

public sealed record PeerInvitation
{
    public PublicIdentityId InviterIdentityId { get; }
    public IdentityKey InviterIdentityKey { get; }
    public RelayEndpoint RelayEndpoint { get; }
    public IdentityKey RelaySigningPublicKey { get; }

    /// <summary>
    /// Canonical relay identity derived from the pinned signing key — two peers reaching
    /// the same relay through different endpoints (LAN vs WAN) agree on this id.
    /// </summary>
    public PublicIdentityId RelayIdentityId => RelayRegistration.DeriveRelayIdentityId(RelaySigningPublicKey);

    private PeerInvitation(
        PublicIdentityId inviterIdentityId,
        IdentityKey inviterIdentityKey,
        RelayEndpoint relayEndpoint,
        IdentityKey relaySigningPublicKey)
    {
        InviterIdentityId = inviterIdentityId;
        InviterIdentityKey = inviterIdentityKey;
        RelayEndpoint = relayEndpoint;
        RelaySigningPublicKey = relaySigningPublicKey;
    }

    public static DomainResult<PeerInvitation> Create(
        PublicIdentityId inviterIdentityId,
        IdentityKey inviterIdentityKey,
        RelayEndpoint relayEndpoint,
        IdentityKey? relaySigningPublicKey)
    {
        if (!inviterIdentityId.IsValid)
            return DomainResult<PeerInvitation>.Failure(new DomainError("INVALID_IDENTITY_ID", "InviterIdentityId cannot be empty."));
        if (inviterIdentityKey is null)
            return DomainResult<PeerInvitation>.Failure(new DomainError("MISSING_IDENTITY_KEY", "InviterIdentityKey is required to pin peer identity."));
        if (relayEndpoint is null)
            return DomainResult<PeerInvitation>.Failure(new DomainError("MISSING_RELAY_ENDPOINT", "RelayEndpoint is required."));
        if (relaySigningPublicKey is null)
            return DomainResult<PeerInvitation>.Failure(new DomainError("MISSING_RELAY_SIGNING_KEY", "RelaySigningPublicKey is required to pin the relay identity."));

        return DomainResult<PeerInvitation>.Success(
            new PeerInvitation(inviterIdentityId, inviterIdentityKey, relayEndpoint, relaySigningPublicKey));
    }

    public DomainResult VerifyFetchedBundle(PreKeyBundle fetchedBundle, ICryptoEngine cryptoEngine)
    {
        ArgumentNullException.ThrowIfNull(cryptoEngine);
        if (fetchedBundle is null)
            return DomainResult.Failure(new DomainError("MISSING_PREKEY_BUNDLE", "Fetched PreKeyBundle cannot be null."));
        if (!fetchedBundle.DeviceId.IsValid)
            return DomainResult.Failure(new DomainError("INVALID_DEVICE_ID", "DeviceId in fetched PreKeyBundle must be valid."));
        if (fetchedBundle.IdentityKey is null || fetchedBundle.SignedPreKey is null || fetchedBundle.SignedPreKeySignature is null)
            return DomainResult.Failure(new DomainError("NULL_KEY_MATERIAL", "IdentityKey, SignedPreKey, and signature cannot be null."));

        if (!CryptographicOperations.FixedTimeEquals(InviterIdentityKey.Span, fetchedBundle.IdentityKey.Span))
            return DomainResult.Failure(new DomainError("IDENTITY_KEY_MISMATCH", "Fetched PreKeyBundle IdentityKey does not match pinned invitation IdentityKey."));

        var valid = cryptoEngine.VerifyEd25519Signature(
            InviterIdentityKey,
            fetchedBundle.SignedPreKey.Span,
            fetchedBundle.SignedPreKeySignature.Span);

        return valid
            ? DomainResult.Success()
            : DomainResult.Failure(new DomainError("INVALID_PREKEY_SIGNATURE", "Signed pre-key signature verification failed against pinned identity key."));
    }
}
