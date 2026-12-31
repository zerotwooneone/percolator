using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk;

namespace Percolator.Application.Tests.TestDoubles;

/// <summary>
/// Controllable blob storage stub for query-path tests: reports a settable
/// <see cref="CachedResult"/> for <see cref="IsCachedLocally"/>, counts downloads, and
/// returns <see cref="NextDownloadResult"/> when set.
/// </summary>
public sealed class StubBlobStorageService : IBlobStorageService
{
    public int DownloadCallCount { get; private set; }
    public bool CachedResult { get; set; }
    public DomainResult<BlobDownloadResult>? NextDownloadResult { get; set; }

    public ValueTask<DomainResult<BlobUploadResult>> UploadBlobAsync(
        BlobUploadRequest request,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        return ValueTask.FromResult(DomainResult<BlobUploadResult>.Failure(
            new DomainError("BLOB_STORAGE_UNAVAILABLE", "Stub blob storage does not persist uploads.")));
    }

    public ValueTask<DomainResult<BlobUploadResult>> UploadGenesisBlobAsync(
        BlobUploadRequest request,
        PublicIdentityId initiatorId,
        RelayEndpoint relayEndpoint,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default) =>
        UploadBlobAsync(request, progress, ct);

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
            new DomainError("BLOB_STORAGE_UNAVAILABLE", "Stub blob storage has no stored blobs.")));
    }

    public bool IsCachedLocally(BlobId blobId) => CachedResult;

    public ValueTask DeleteLocalCacheAsync(BlobId blobId, CancellationToken ct = default)
    {
        return ValueTask.CompletedTask;
    }
}
