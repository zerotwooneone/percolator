using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.PluginSdk;

public interface IBlobStorageService
{
    /// <summary>
    /// Strips EXIF metadata, encrypts (chunked STREAM AEAD), and stages/transfers media:
    /// - RelayHosted or P2PSwarm: uploads to the channel's designated relay or stages chunks for swarm retrieval.
    /// Returns a compact BlobReference suitable for embedding in an E2EE chat message.
    /// </summary>
    ValueTask<DomainResult<BlobUploadResult>> UploadBlobAsync(
        BlobUploadRequest request,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>
    /// Genesis variant of <see cref="UploadBlobAsync"/> for blobs uploaded before the channel
    /// exists in the local repository (group genesis avatar — the encrypted reference must be
    /// produced before genesis commit). Skips the channel-topology lookup: the caller supplies
    /// the target relay endpoint and the initiator whose active mailbox binding on that relay
    /// authorizes the upload. The channel-existence check remains load-bearing for all
    /// post-genesis uploads via <see cref="UploadBlobAsync"/>.
    /// </summary>
    ValueTask<DomainResult<BlobUploadResult>> UploadGenesisBlobAsync(
        BlobUploadRequest request,
        PublicIdentityId initiatorId,
        RelayEndpoint relayEndpoint,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>
    /// Downloads, verifies chunk authentication tags, and decrypts the media payload.
    /// Uses local disk cache if previously downloaded. Supports byte-range resumption.
    /// </summary>
    ValueTask<DomainResult<BlobDownloadResult>> DownloadBlobAsync(
        BlobDownloadRequest request,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>
    /// Checks whether the blob is currently available in the local cache without network I/O.
    /// </summary>
    bool IsCachedLocally(BlobId blobId);

    /// <summary>
    /// Removes an expired or deleted blob from local disk cache.
    /// </summary>
    ValueTask DeleteLocalCacheAsync(BlobId blobId, CancellationToken ct = default);
}
