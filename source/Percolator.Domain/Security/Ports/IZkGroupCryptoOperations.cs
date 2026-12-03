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
/// Port for ZK group key generation and derivation operations.
/// Implementations wrap the concrete zero-knowledge group crypto backend
/// (Infrastructure / test harness). Application services must never inline raw key derivation.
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
    /// Derives the per-member authentication credential MAC binding the member identity
    /// to the group master key. Used as input to ZK presentation generation.
    /// </summary>
    AuthCredentialMacBytes DeriveAuthCredentialMac(GroupMasterKey masterKey, PublicIdentityId memberIdentityId);
}
