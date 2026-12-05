using Percolator.Domain.Common;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Security.Ports;

/// <summary>
/// Freshly generated client-side key material for a new group.
/// </summary>
public sealed record ZkGroupKeyMaterial(
    GroupMasterKey MasterKey,
    ZkGroupPublicParams PublicParams,
    BlobKey BlobKey);

/// <summary>
/// Port for Signal Groups V2 (zkgroup) key generation, derivation, and deterministic
/// UUID encryption operations. Implementations wrap the concrete zero-knowledge group crypto
/// backend (Infrastructure / test harness). Application services must never inline raw key derivation.
/// </summary>
public interface IZkGroupCryptoOperations
{
    /// <summary>
    /// Generates a fresh <see cref="GroupMasterKey"/> and derives the corresponding
    /// public parameters and blob encryption key.
    /// </summary>
    ZkGroupKeyMaterial GenerateGroupMaterial();

    /// <summary>
    /// Derives the group public parameters from an existing master key
    /// (used by invitees to validate the parameters received in an invitation).
    /// </summary>
    ZkGroupPublicParams DerivePublicParams(GroupMasterKey masterKey);

    /// <summary>
    /// Derives the shared group blob encryption key from the master key.
    /// </summary>
    BlobKey DeriveBlobKey(GroupMasterKey masterKey);

    /// <summary>
    /// Deterministically encrypts a member's ACI into the 65-byte <see cref="UuidCiphertextBytes"/>
    /// under the group's secret params. Equality of ciphertexts is equality of members, enabling
    /// zero-knowledge role/membership enforcement on the blind Relay.
    /// </summary>
    UuidCiphertextBytes EncryptAci(GroupMasterKey masterKey, PublicIdentityId aci);

    /// <summary>
    /// Decrypts a <see cref="UuidCiphertextBytes"/> back into the member's plaintext ACI.
    /// Client-side only — the blind Relay never decrypts.
    /// </summary>
    DomainResult<PublicIdentityId> DecryptAci(GroupMasterKey masterKey, UuidCiphertextBytes ciphertext);
}
