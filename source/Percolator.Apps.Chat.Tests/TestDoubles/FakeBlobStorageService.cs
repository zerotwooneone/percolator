using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

/// <summary>
/// No-op blob storage for tests that do not exercise out-of-band attachment flows.
/// </summary>
public sealed class FakeBlobStorageService : IBlobStorageService
{
    public int DownloadCallCount { get; private set; }
    public DomainResult<BlobDownloadResult>? NextDownloadResult { get; set; }

    /// <summary>
    /// Optional upload override for tests that exercise out-of-band blob uploads
    /// (e.g. group avatar flow). When set, it receives the request and produces the
    /// result; when null, uploads fail as before.
    /// </summary>
    public Func<BlobUploadRequest, DomainResult<BlobUploadResult>>? UploadHandler { get; set; }
    public List<BlobUploadRequest> UploadRequests { get; } = [];

    public ValueTask<DomainResult<BlobUploadResult>> UploadBlobAsync(
        BlobUploadRequest request,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        UploadRequests.Add(request);
        if (UploadHandler is { } handler)
        {
            return ValueTask.FromResult(handler(request));
        }

        return ValueTask.FromResult(DomainResult<BlobUploadResult>.Failure(
            new DomainError("BLOB_STORAGE_UNAVAILABLE", "Fake blob storage does not persist uploads.")));
    }

    /// <summary>Genesis uploads recorded as (request, initiator, endpoint) triples.</summary>
    public List<(BlobUploadRequest Request, PublicIdentityId InitiatorId, RelayEndpoint RelayEndpoint)> GenesisUploads { get; } = [];

    public ValueTask<DomainResult<BlobUploadResult>> UploadGenesisBlobAsync(
        BlobUploadRequest request,
        PublicIdentityId initiatorId,
        RelayEndpoint relayEndpoint,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        GenesisUploads.Add((request, initiatorId, relayEndpoint));
        return UploadBlobAsync(request, progress, ct);
    }

    public ValueTask<DomainResult<BlobDownloadResult>> DownloadBlobAsync(
        BlobDownloadRequest request,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        DownloadCallCount++;
        if (NextDownloadResult is { } next)
        {
            return ValueTask.FromResult(next);
        }

        return ValueTask.FromResult(DomainResult<BlobDownloadResult>.Failure(
            new DomainError("BLOB_STORAGE_UNAVAILABLE", "Fake blob storage has no stored blobs.")));
    }

    public bool IsCachedLocally(BlobId blobId) => false;

    public ValueTask DeleteLocalCacheAsync(BlobId blobId, CancellationToken ct = default)
    {
        return ValueTask.CompletedTask;
    }
}
