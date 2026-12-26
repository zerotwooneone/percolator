namespace Percolator.Infrastructure.Persistence.Entities;

using System;

public sealed class VaultIdentityKeyEntity
{
    public Guid Id { get; set; }
    public byte[] PrivateKey { get; set; } = Array.Empty<byte>();
    public byte[] PublicKey { get; set; } = Array.Empty<byte>();
    public byte[] ProfileKey { get; set; } = Array.Empty<byte>();
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed class VaultSignedPreKeyEntity
{
    public Guid OwnerIdentityId { get; set; }
    public uint DeviceId { get; set; }
    public uint KeyId { get; set; } = 1;
    public bool IsCurrent { get; set; } = true;
    public byte[] PrivateKey { get; set; } = Array.Empty<byte>();
    public byte[] PublicKey { get; set; } = Array.Empty<byte>();
    public byte[] Signature { get; set; } = Array.Empty<byte>();
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed class VaultOneTimePreKeyEntity
{
    public Guid OwnerIdentityId { get; set; }
    public uint DeviceId { get; set; }
    public uint KeyId { get; set; }
    public byte[] PrivateKey { get; set; } = Array.Empty<byte>();
    public byte[] PublicKey { get; set; } = Array.Empty<byte>();
    public bool IsConsumed { get; set; }
    public DateTimeOffset? ConsumedAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>
/// A local ML-KEM-1024 last-resort signed pre-key (<c>PQSPK</c>) generation. Both halves are
/// persisted: the private key decapsulates responder handshakes and the public key is needed
/// to reconstruct the PQXDH associated data (<c>AD = IK_A || IK_B || PQPK_B</c>).
/// </summary>
public sealed class VaultPqSignedPreKeyEntity
{
    public Guid OwnerIdentityId { get; set; }
    public uint DeviceId { get; set; }
    public uint KeyId { get; set; } = 1;
    public bool IsCurrent { get; set; } = true;
    public byte[] PrivateKey { get; set; } = Array.Empty<byte>();   // 3169 bytes
    public byte[] PublicKey { get; set; } = Array.Empty<byte>();    // 1569 bytes
    public byte[] Signature { get; set; } = Array.Empty<byte>();    // 64 bytes
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>
/// A local ML-KEM-1024 one-time pre-key (<c>PQOPK</c>). Consumption zeroizes the private key
/// and flips <see cref="IsConsumed"/>; the row is retained so key ids stay monotonically
/// increasing and never collide with the signed-table sequence.
/// </summary>
public sealed class VaultPqOneTimePreKeyEntity
{
    public Guid OwnerIdentityId { get; set; }
    public uint DeviceId { get; set; }
    public uint KeyId { get; set; }
    public byte[] PrivateKey { get; set; } = Array.Empty<byte>();   // 3169 bytes
    public byte[] PublicKey { get; set; } = Array.Empty<byte>();    // 1569 bytes
    public byte[] Signature { get; set; } = Array.Empty<byte>();    // 64 bytes
    public bool IsConsumed { get; set; }
    public DateTimeOffset? ConsumedAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>
/// Durable replay gate for responder-side PQXDH pre-key usage (libsignal
/// <c>KyberPreKeyStore::mark_kyber_pre_key_used</c>): once a <c>(PqPreKeyId, SignedPreKeyId, BaseKey)</c>
/// triple has produced a verified handshake, any retransmitted initiation with the same
/// triple is rejected — surviving app restarts, unlike the volatile in-memory replay filter.
/// </summary>
public sealed class VaultUsedPreKeyBaseKeyEntity
{
    public Guid OwnerIdentityId { get; set; }
    public uint DeviceId { get; set; }
    public uint PqPreKeyId { get; set; }
    public uint SignedPreKeyId { get; set; }
    public byte[] BaseKey { get; set; } = Array.Empty<byte>();   // 32-byte initiator ephemeral (base) key
    public DateTimeOffset UsedAtUtc { get; set; }
}
