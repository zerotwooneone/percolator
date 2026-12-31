using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.PluginSdk;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

/// <summary>
/// Blob storage test double for attachment-upload tests: captures each upload request
/// (including the plaintext that would be chunked/encrypted), returns a fabricated
/// <see cref="BlobReference"/> on success, and can fail a specific call index to exercise
/// partial-failure batch behavior. Download supports a seeded result for round-trip tests.
/// </summary>
public sealed class RecordingBlobStorageService : IBlobStorageService
{
    private readonly List<BlobUploadRequest> _requests = new();
    private readonly List<byte[]> _capturedPayloads = new();
    private int _callIndex;

    /// <summary>Requests received, in order.</summary>
    public IReadOnlyList<BlobUploadRequest> Requests => _requests;

    /// <summary>Plaintext content captured per request, in order (what the encrypt layer would receive).</summary>
    public IReadOnlyList<byte[]> CapturedPayloads => _capturedPayloads;

    /// <summary>When set, that zero-based call fails with this error.</summary>
    public int? FailOnCallIndex { get; set; }

    /// <summary>Seeded download result for round-trip tests.</summary>
    public DomainResult<BlobDownloadResult>? NextDownloadResult { get; set; }

    public ValueTask<DomainResult<BlobUploadResult>> UploadBlobAsync(
        BlobUploadRequest request,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        var index = _callIndex++;
        _requests.Add(request);

        if (FailOnCallIndex == index)
        {
            _capturedPayloads.Add(Array.Empty<byte>());
            return ValueTask.FromResult(DomainResult<BlobUploadResult>.Failure(
                new DomainError("RELAY_UPLOAD_REJECTED", "Simulated relay upload failure.")));
        }

        var payload = new MemoryStream();
        request.ContentStream.CopyTo(payload);
        _capturedPayloads.Add(payload.ToArray());

        var sha = new byte[32];
        sha[0] = (byte)(index + 1);
        var reference = new BlobReference
        {
            Id = BlobId.FromSha256(sha),
            CiphertextSha256 = sha,
            EncryptionKey = new byte[32],
            BaseNonce = new byte[8],
            PlaintextSizeBytes = payload.Length,
            CiphertextSizeBytes = payload.Length + 16,
            MimeType = request.MimeType,
            ExpiresAtUtc = DateTimeOffset.UtcNow.Add(request.TimeToLive ?? TimeSpan.FromDays(14)),
            StorageMode = BlobStorageMode.RelayHosted,
            RelayEndpointUri = "https://relay.test/blob",
            Waveform = request.Waveform,
            Width = request.Width,
            Height = request.Height,
        };

        return ValueTask.FromResult(DomainResult<BlobUploadResult>.Success(
            new BlobUploadResult(reference, BlobStorageMode.RelayHosted)));
    }

    /// <summary>Genesis uploads recorded as (initiator, endpoint) pairs alongside the normal request list.</summary>
    public List<(PublicIdentityId InitiatorId, RelayEndpoint RelayEndpoint)> GenesisUploads { get; } = [];

    public ValueTask<DomainResult<BlobUploadResult>> UploadGenesisBlobAsync(
        BlobUploadRequest request,
        PublicIdentityId initiatorId,
        RelayEndpoint relayEndpoint,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        GenesisUploads.Add((initiatorId, relayEndpoint));
        return UploadBlobAsync(request, progress, ct);
    }

    public ValueTask<DomainResult<BlobDownloadResult>> DownloadBlobAsync(
        BlobDownloadRequest request,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (NextDownloadResult is { } next)
        {
            return ValueTask.FromResult(next);
        }

        return ValueTask.FromResult(DomainResult<BlobDownloadResult>.Failure(
            new DomainError("BLOB_STORAGE_UNAVAILABLE", "Recording blob storage has no stored blobs.")));
    }

    public bool IsCachedLocally(BlobId blobId) => false;

    public ValueTask DeleteLocalCacheAsync(BlobId blobId, CancellationToken ct = default) =>
        ValueTask.CompletedTask;
}
