using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Media;

/// <summary>
/// Default <see cref="IRelayedAttachmentUploadService"/>: composes
/// <see cref="MediaMetadataSanitizer"/> (pre-encrypt metadata scrub) over
/// <see cref="ChatMediaService"/>/IBlobStorageService (chunked AEAD encrypt + relay upload).
/// </summary>
public sealed class RelayedAttachmentUploadService : IRelayedAttachmentUploadService
{
    public const long MaxAttachmentBytesLimit = ChatMediaService.MaxAttachmentBytes;

    /// <summary>Matches the BlobStorageService relay-side default when callers do not override.</summary>
    public static readonly TimeSpan DefaultTimeToLive = TimeSpan.FromDays(14);

    private readonly ChatMediaService _mediaService;
    private readonly MediaMetadataSanitizer _sanitizer;

    public RelayedAttachmentUploadService(
        ChatMediaService mediaService,
        MediaMetadataSanitizer sanitizer)
    {
        _mediaService = mediaService ?? throw new ArgumentNullException(nameof(mediaService));
        _sanitizer = sanitizer ?? throw new ArgumentNullException(nameof(sanitizer));
    }

    /// <inheritdoc />
    public long MaxAttachmentBytes => MaxAttachmentBytesLimit;

    /// <inheritdoc />
    public TimeSpan DefaultBlobTimeToLive => DefaultTimeToLive;

    /// <inheritdoc />
    public async ValueTask<DomainResult<MediaAttachmentDto>> UploadAsync(
        RelayedAttachmentSource source,
        ChannelId channelId,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(source.ContentStream);

        if (string.IsNullOrWhiteSpace(source.ContentType))
        {
            return DomainResult<MediaAttachmentDto>.Failure(new DomainError(
                "INVALID_ATTACHMENT_TYPE", "Attachment content type is required."));
        }

        // Early reject on declared length so oversized files fail before staging.
        if (source.ContentStream.CanSeek && source.ContentStream.Length > MaxAttachmentBytes)
        {
            return TooLargeError();
        }

        // Stage → sanitize (pre-encrypt metadata scrub) → hand the clean stream to the
        // encrypting upload path. Non-scrubbed types pass through without a copy.
        var stagedResult = await StageAndSanitizeAsync(source, ct).ConfigureAwait(false);
        if (stagedResult.IsFailure)
        {
            return DomainResult<MediaAttachmentDto>.Failure(stagedResult.Error);
        }

        var staged = stagedResult.Value;
        var sanitizedStream = staged.Stream;
        try
        {
            long byteSize = sanitizedStream.CanSeek ? sanitizedStream.Length : 0;

            if (byteSize <= 0)
            {
                return DomainResult<MediaAttachmentDto>.Failure(new DomainError(
                    "INVALID_ATTACHMENT_SIZE", "Attachment payload is empty."));
            }

            if (byteSize > MaxAttachmentBytes)
            {
                return TooLargeError();
            }

            return await _mediaService.UploadOutOfBandAttachmentAsync(
                sanitizedStream,
                byteSize,
                channelId,
                source.FileName,
                source.ContentType,
                source.Width,
                source.Height,
                source.Waveform,
                source.TimeToLive ?? DefaultTimeToLive,
                ct).ConfigureAwait(false);
        }
        finally
        {
            // Dispose only streams we created; the caller owns a pass-through source stream.
            if (staged.Owned)
            {
                await sanitizedStream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<RelayedAttachmentBatchResult> UploadManyAsync(
        IReadOnlyList<RelayedAttachmentSource> sources,
        ChannelId channelId,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var outcomes = new List<RelayedAttachmentOutcome>(sources.Count);

        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            DomainResult<MediaAttachmentDto> result;
            try
            {
                // Sequential per-item upload: a single blob failure is captured here and
                // never aborts the remaining attachments in the send.
                result = await UploadAsync(source, channelId, progress, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = DomainResult<MediaAttachmentDto>.Failure(new DomainError(
                    "ATTACHMENT_UPLOAD_FAILED",
                    $"Attachment upload failed unexpectedly: {ex.GetType().Name}."));
            }

            outcomes.Add(new RelayedAttachmentOutcome(i, source?.FileName, result));
        }

        return new RelayedAttachmentBatchResult(outcomes);
    }

    /// <inheritdoc />
    public async ValueTask<DomainResult<BlobDownloadResult>> DownloadAsync(
        MediaAttachmentDto attachment,
        PublicIdentityId? remotePeerId = null,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        return await _mediaService
            .DownloadOutOfBandAttachmentAsync(attachment, remotePeerId, progress, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Stream produced by staging; <see cref="Owned"/> marks service-created buffers.</summary>
    private readonly record struct StagedStream(Stream Stream, bool Owned);

    private async ValueTask<DomainResult<StagedStream>> StageAndSanitizeAsync(
        RelayedAttachmentSource source, CancellationToken ct)
    {
        if (_sanitizer.RequiresSanitization(source.ContentType))
        {
            // Scrub metadata-bearing segments BEFORE the payload reaches the
            // chunking/encryption layer (HAZ-PAYLOAD-METADATA-EXPOSURE).
            var sanitized = await _sanitizer.SanitizeAsync(source.ContentStream, source.ContentType, ct)
                .ConfigureAwait(false);
            return DomainResult<StagedStream>.Success(new StagedStream(sanitized, Owned: true));
        }

        if (source.ContentStream.CanSeek)
        {
            return DomainResult<StagedStream>.Success(new StagedStream(source.ContentStream, Owned: false));
        }

        // Non-seekable, non-image payload: stage to memory bounded by the size limit so the
        // upload request has a declared length and oversize payloads are rejected early.
        var staged = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await source.ContentStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)
                   .ConfigureAwait(false)) > 0)
        {
            if (staged.Length + read > MaxAttachmentBytes)
            {
                await staged.DisposeAsync().ConfigureAwait(false);
                return DomainResult<StagedStream>.Failure(TooLargeError().Error);
            }

            await staged.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        staged.Position = 0;
        return DomainResult<StagedStream>.Success(new StagedStream(staged, Owned: true));
    }

    private static DomainResult<MediaAttachmentDto> TooLargeError() =>
        DomainResult<MediaAttachmentDto>.Failure(new DomainError(
            "ATTACHMENT_TOO_LARGE",
            $"Attachment exceeds maximum size limit of {MaxAttachmentBytesLimit} bytes (50 MB)."));
}
