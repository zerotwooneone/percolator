using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Identities.Ports;

/// <summary>
/// A persisted signed pre-key with its assigned key id, public half, identity-key
/// signature, and creation timestamp. Multiple generations are retained so in-flight
/// handshakes keep decrypting across rotation; <see cref="IPrivatePreKeyStore.GetSignedPreKeyAsync"/>
/// returns the current generation.
/// </summary>
public sealed record StoredSignedPreKey(
    SignedPreKeyId KeyId,
    EphemeralPrivateKey PrivateKey,
    DhPublicKey PublicKey,
    DeviceLinkProof Signature,
    DateTimeOffset CreatedAtUtc);

/// <summary>A persisted one-time pre-key's public half (the private half is consumed/discarded).</summary>
public sealed record StoredOneTimePreKey(
    uint KeyId,
    DhPublicKey PublicKey);

/// <summary>A freshly generated one-time pre-key pair awaiting persistence.</summary>
public sealed record OneTimePreKeyMaterial(
    uint KeyId,
    EphemeralPrivateKey PrivateKey,
    DhPublicKey PublicKey);

/// <summary>
/// A persisted post-quantum (ML-KEM-1024) pre-key with both private and public halves.
/// The public half is retained so the responder can reconstruct the PQXDH associated data
/// (<c>AD = IK_A || IK_B || PQPK_B</c>) for the initial 0-RTT AEAD message. <see cref="IsLastResort"/>
/// distinguishes the reusable last-resort signed key (<c>PQSPK</c>) from single-use one-time
/// keys (<c>PQOPK</c>).
/// </summary>
public sealed record StoredPqPreKey(
    PqPreKeyId KeyId,
    PqPreKeyPrivateBytes PrivateKey,
    PqPreKeyPublicBytes PublicKey,
    DeviceLinkProof Signature,
    bool IsLastResort,
    DateTimeOffset CreatedAtUtc);

/// <summary>A freshly generated PQ one-time pre-key pair (plus its identity-key signature) awaiting persistence.</summary>
public sealed record PqPreKeyMaterial(
    PqPreKeyId KeyId,
    PqPreKeyPrivateBytes PrivateKey,
    PqPreKeyPublicBytes PublicKey,
    DeviceLinkProof Signature);

/// <summary>
/// Port for retrieving and persisting the local device's private signed pre-keys and one-time pre-keys.
/// Used by the receiver during X3DH responder handshakes to compute master shared secrets.
/// </summary>
public interface IPrivatePreKeyStore
{
    /// <summary>
    /// Returns the private half of a signed pre-key. When <paramref name="signedPreKeyId"/> is
    /// null the current generation is returned; otherwise the specific generation is returned
    /// (or null when it has been pruned).
    /// </summary>
    Task<EphemeralPrivateKey?> GetSignedPreKeyPrivateAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        SignedPreKeyId? signedPreKeyId = null,
        CancellationToken cancellationToken = default);

    Task<EphemeralPrivateKey?> TryConsumeOneTimePreKeyPrivateAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        uint keyId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Non-destructive read of an unconsumed one-time pre-key's private half (owned clone).
    /// The responder reads keys before AEAD verification and only consumes after success.
    /// </summary>
    Task<EphemeralPrivateKey?> GetOneTimePreKeyPrivateAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        uint keyId,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the current signed pre-key (<c>IsCurrent</c>), or null when none exists.</summary>
    Task<StoredSignedPreKey?> GetSignedPreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a new signed pre-key generation: assigns the next monotonically increasing key id,
    /// marks it current, and demotes any previous generation. Older generations are retained for
    /// pruning. Returns the assigned key id.
    /// </summary>
    Task<SignedPreKeyId> StoreSignedPreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        EphemeralPrivateKey privateKey,
        DhPublicKey publicKey,
        DeviceLinkProof signature,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes signed pre-key generations older than <paramref name="olderThanUtc"/>, always
    /// retaining the <paramref name="minRetainedCount"/> most recent generations and never
    /// deleting the current one. Private key bytes are zeroized before deletion.
    /// Returns the number of generations deleted.
    /// </summary>
    Task<int> PruneSignedPreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        DateTimeOffset olderThanUtc,
        int minRetainedCount = 3,
        CancellationToken cancellationToken = default);

    /// <summary>Counts unconsumed one-time pre-keys remaining in the local pool.</summary>
    Task<int> CountAvailableOneTimePreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        CancellationToken cancellationToken = default);

    Task StoreOneTimePreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        IEnumerable<OneTimePreKeyMaterial> keys,
        CancellationToken cancellationToken = default);

    Task<uint> GetNextOneTimePreKeyIdAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a new PQ last-resort signed pre-key (<c>PQSPK</c>) generation: assigns the next
    /// monotonically increasing key id, marks it current, and demotes any previous generation.
    /// Older generations are retained for pruning so in-flight handshakes keep decrypting across
    /// rotation. Returns the assigned key id.
    /// </summary>
    Task<PqPreKeyId> StorePqSignedPreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        PqPreKeyPrivateBytes privateKey,
        PqPreKeyPublicBytes publicKey,
        DeviceLinkProof signature,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns a stored PQ last-resort signed pre-key (both halves). When <paramref name="keyId"/>
    /// is null the current generation is returned; otherwise the specific generation is returned
    /// (or null when it has been pruned). Never consumed or deleted by reads.
    /// </summary>
    Task<StoredPqPreKey?> GetPqSignedPreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        PqPreKeyId? keyId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes PQ signed pre-key generations older than <paramref name="olderThanUtc"/>, always
    /// retaining the <paramref name="minRetainedCount"/> most recent generations and never
    /// deleting the current one. Private key bytes are zeroized before deletion.
    /// Returns the number of generations deleted.
    /// </summary>
    Task<int> PrunePqSignedPreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        DateTimeOffset olderThanUtc,
        int minRetainedCount = 3,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically removes a PQ one-time pre-key (<c>PQOPK</c>) and returns both halves, or null
    /// when no such key exists (already consumed or never published).
    /// </summary>
    Task<StoredPqPreKey?> TryConsumePqOneTimePreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        PqPreKeyId keyId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Non-destructive read of an unconsumed PQ one-time pre-key (<c>PQOPK</c>) — owned clone,
    /// or null when absent/consumed. The responder consumes only after AEAD verification.
    /// </summary>
    Task<StoredPqPreKey?> GetPqOneTimePreKeyAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        PqPreKeyId keyId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Durable replay gate (libsignal <c>KyberPreKeyStore::mark_kyber_pre_key_used</c>): records the
    /// <c>(pqPreKeyId, signedPreKeyId, initiatorBaseKey)</c> triple of a handshake that passed AEAD
    /// verification. Returns <c>false</c> when the triple was already recorded (replay detected);
    /// survives restarts unlike the volatile in-memory filter.
    /// </summary>
    Task<bool> TryRecordPreKeyHandshakeUsedAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        PqPreKeyId pqPreKeyId,
        SignedPreKeyId signedPreKeyId,
        DhPublicKey initiatorBaseKey,
        DateTimeOffset usedAtUtc,
        CancellationToken cancellationToken = default);

    Task StorePqOneTimePreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        IEnumerable<PqPreKeyMaterial> keys,
        CancellationToken cancellationToken = default);

    /// <summary>Counts unconsumed PQ one-time pre-keys remaining in the local pool.</summary>
    Task<int> CountAvailablePqOneTimePreKeysAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the next free PQ pre-key id. PQ signed and one-time keys share one monotonically
    /// increasing id sequence so a <see cref="PqPreKeyId"/> never collides across the two tables
    /// (responder lookups try the one-time table first, then fall back to the last-resort key).
    /// </summary>
    Task<PqPreKeyId> GetNextPqPreKeyIdAsync(
        PublicIdentityId ownerId,
        DeviceId deviceId,
        CancellationToken cancellationToken = default);
}
