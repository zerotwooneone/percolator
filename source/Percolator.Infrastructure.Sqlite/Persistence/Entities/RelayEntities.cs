namespace Percolator.Infrastructure.Persistence.Entities;

using System;

public sealed class PeerDeviceRegistrationEntity
{
    public Guid OwnerIdentityId { get; set; }
    public Guid PeerIdentityId { get; set; }
    public Guid RelayIdentityId { get; set; }
    public uint DeviceId { get; set; }
    public uint RegistrationId { get; set; }
}

public sealed class RelayPreKeyEntity
{
    public byte[] RoutingToken { get; set; } = Array.Empty<byte>();   // 16-byte owner identity ID — PK component
    public uint DeviceId { get; set; }
    public uint RegistrationId { get; set; } = 1u;
    public byte[] IdentityKey { get; set; } = Array.Empty<byte>();
    public byte[] SignedPreKey { get; set; } = Array.Empty<byte>();
    public byte[] SignedPreKeySignature { get; set; } = Array.Empty<byte>();
    public uint SignedPreKeyId { get; set; } = 1;
    public uint PqLastResortKeyId { get; set; }
    public byte[] PqLastResortPublicKey { get; set; } = Array.Empty<byte>();   // 1569 bytes
    public byte[] PqLastResortSignature { get; set; } = Array.Empty<byte>();   // 64 bytes
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class RelayOneTimePreKeyEntity
{
    public byte[] OwnerRoutingToken { get; set; } = Array.Empty<byte>(); // 16 bytes
    public uint DeviceId { get; set; }
    public uint PreKeyId { get; set; }
    public byte[] PublicKey { get; set; } = Array.Empty<byte>(); // 32 bytes
}

/// <summary>
/// A hosted ML-KEM-1024 one-time pre-key (<c>PQOPK</c>) on the relay: public half plus its
/// identity-key signature. Rows are deleted atomically on dispense — single-use enforced
/// by the blind relay itself.
/// </summary>
public sealed class RelayPqOneTimePreKeyEntity
{
    public byte[] OwnerRoutingToken { get; set; } = Array.Empty<byte>(); // 16 bytes
    public uint DeviceId { get; set; }
    public uint PreKeyId { get; set; }
    public byte[] PublicKey { get; set; } = Array.Empty<byte>();  // 1569 bytes
    public byte[] Signature { get; set; } = Array.Empty<byte>();  // 64 bytes
}

public sealed class PendingMailboxRegistrationEntity
{
    public string RelayId { get; set; } = string.Empty;
    public byte[] ApplicantRoutingToken { get; set; } = Array.Empty<byte>();
    public byte[] ApplicantIdentityKey { get; set; } = Array.Empty<byte>(); // 32 bytes
    public int Status { get; set; }
    public DateTimeOffset RequestedAtUtc { get; set; }
    public DateTimeOffset? DecidedAtUtc { get; set; }
}

public sealed class LocalRelayAssociationEntity
{
    public string RelayId { get; set; } = string.Empty;
    public byte[] AuthorizedRoutingToken { get; set; } = Array.Empty<byte>();
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed class RelayProfileSlotEntity
{
    public byte[] BlindedLocator { get; set; } = Array.Empty<byte>();
    public byte[] WriteTokenHash { get; set; } = Array.Empty<byte>();
    public byte[] Ciphertext { get; set; } = Array.Empty<byte>();
    public byte[] Nonce { get; set; } = Array.Empty<byte>();
    public uint Revision { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
}

public sealed class RelayLedgerEpochEntity
{
    public Guid ChannelId { get; set; }
    public Guid RelayIdentityId { get; set; }
    public uint CurrentEpoch { get; set; }
    public byte[] EncryptedTitle { get; set; } = Array.Empty<byte>();
    public byte[] EncryptedDisappearingTimer { get; set; } = Array.Empty<byte>();
    /// <summary>Opaque blob-key-encrypted group avatar reference; NULL = no custom avatar.</summary>
    public byte[]? EncryptedAvatar { get; set; }
    /// <summary>Opaque blob-key-encrypted group description; NULL = no description.</summary>
    public byte[]? EncryptedDescription { get; set; }
    public byte[] ZkPublicParams { get; set; } = Array.Empty<byte>();
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>
/// Active group member entry persisted on the blind relay, keyed by (ChannelId, UuidCiphertext).
/// </summary>
public sealed class RelayLedgerActiveMemberEntity
{
    public Guid ChannelId { get; set; }
    public byte[] UuidCiphertext { get; set; } = Array.Empty<byte>(); // 65 bytes
    public int Role { get; set; }
    public uint JoinedAtEpoch { get; set; }
    public DateTimeOffset JoinedAtUtc { get; set; }
    public byte[]? EncryptedProfileCredential { get; set; }
}

/// <summary>
/// Pending group member entry persisted on the blind relay, keyed by (ChannelId, UuidCiphertext).
/// </summary>
public sealed class RelayLedgerPendingMemberEntity
{
    public Guid ChannelId { get; set; }
    public byte[] UuidCiphertext { get; set; } = Array.Empty<byte>(); // 65 bytes
    public int Role { get; set; }
    public byte[] AddedByCiphertext { get; set; } = Array.Empty<byte>(); // 65 bytes
    public DateTimeOffset InvitedAtUtc { get; set; }
}

/// <summary>
/// The relay host's zkgroup <c>ServerSecretParams</c>, generated once per relay identity and
/// persisted in the encrypted vault. Never leaves the relay.
/// </summary>
public sealed class RelayServerSecretParamsEntity
{
    public Guid RelayIdentityId { get; set; }
    public byte[] SecretParams { get; set; } = Array.Empty<byte>();
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>
/// Blind trust-on-first-use pin binding an ACI (<c>PublicIdentityId</c>) to the Ed25519
/// identity key that first proved possession of it during credential issuance. Independent of
/// mailbox routing tokens — no mailbox-to-identity link is persisted. Subsequent issuance
/// requests for the same ACI must present a signature verifying under the pinned key.
/// </summary>
public sealed class RelayAciIdentityKeyPinEntity
{
    public byte[] Aci { get; set; } = Array.Empty<byte>();           // 16 bytes — PK
    public byte[] IdentityKey { get; set; } = Array.Empty<byte>();   // 32 bytes
    public DateTimeOffset PinnedAtUtc { get; set; }
}

public sealed class RelayRegistrationEntity
{
    public Guid RelayIdentityId { get; set; }
    public string Endpoint { get; set; } = string.Empty;
    public byte[]? PinnedCertificateSha256 { get; set; }
    public byte[] RelaySigningPublicKey { get; set; } = Array.Empty<byte>();
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed class RelayMailboxBindingEntity
{
    public Guid RelayIdentityId { get; set; }
    public Guid OwnerIdentityId { get; set; }
    public uint DeviceId { get; set; } = 1u;
    public uint RegistrationId { get; set; } = 1u;
    public byte[] RoutingToken { get; set; } = Array.Empty<byte>();
    public byte[] DrainToken { get; set; } = Array.Empty<byte>();
    public byte[]? PreviousDrainToken { get; set; }
    public DateTimeOffset LinkedAtUtc { get; set; }
    public DateTimeOffset? MailboxProvisionedUtc { get; set; }
    public int Status { get; set; } = 1; // 1 = Enabled, 2 = Disabled
}


public sealed class RelayMailboxCapabilityEntity
{
    public byte[] RoutingToken { get; set; } = Array.Empty<byte>();   // PK — 20 bytes (16B OwnerIdentityId || 4B DeviceId)
    public Guid OwnerIdentityId { get; set; }
    public uint DeviceId { get; set; }
    public uint RegistrationId { get; set; } = 1u;
    public byte[] DeliveryToken { get; set; } = Array.Empty<byte>();  // SHA-256 digest (32B); legacy rows may hold the raw 16B token
    public byte[] DrainToken { get; set; } = Array.Empty<byte>();     // 32 bytes — always a digest
    public byte[] IdentityKey { get; set; } = Array.Empty<byte>();    // 32 bytes — account IK pinned at first claim; empty on legacy rows
}

public sealed class RelayMailboxAuthorizedTokenEntity
{
    public byte[] RoutingToken { get; set; } = Array.Empty<byte>();   // composite PK {RoutingToken, Ordinal}
    public int Ordinal { get; set; }                                  // ring-buffer position (cap 10)
    public byte[] DeliveryToken { get; set; } = Array.Empty<byte>();
}

public sealed class RelayQueuedEnvelopeEntity
{
    public string QueueId { get; set; } = string.Empty;               // PK
    public byte[] RoutingToken { get; set; } = Array.Empty<byte>();   // FK → capability, indexed
    public Guid OwnerIdentityId { get; set; }
    public uint DeviceId { get; set; }
    public long Ordinal { get; set; }                                 // app-assigned enqueue order (max+1 at insert; permuted by ShuffleQueue)
    public byte[] EnvelopePayload { get; set; } = Array.Empty<byte>();
    public uint EnvelopeType { get; set; } = 1u;
    public DateTimeOffset EnqueuedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
}
