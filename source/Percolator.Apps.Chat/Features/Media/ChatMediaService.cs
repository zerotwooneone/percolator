using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Media;

public sealed class ChatMediaService
{
    public const long InlineThresholdBytes = 32 * 1024; // 32 KB
    public const long MaxAttachmentBytes = 50 * 1024 * 1024; // 50 MB

    private readonly IBlobStorageService _blobStorage;

    public ChatMediaService(IBlobStorageService blobStorage)
    {
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
    }

    public bool IsInlineEligible(long byteSize) => byteSize >= 0 && byteSize <= InlineThresholdBytes;

    public string? SanitizeFileName(string? fileName, string contentType) =>
        SanitizeMediaFileName(fileName, contentType);

    // Explicit cross-platform set: Path.GetInvalidFileNameChars() is host-dependent
    // (only '\0' and '/' on Linux/macOS). Control chars are covered by ContainsControlChar.
    private static readonly char[] InvalidFileNameChars =
        ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    // Windows device names are reserved even with an extension ("CON.txt" still opens CON).
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string? SanitizeMediaFileName(string? fileName, string contentType)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        // Section 2.6: Photo/video/audio filenames are stripped client-side before transmission
        if (!string.IsNullOrEmpty(contentType) &&
            (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
             contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
             contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        string normalized = fileName.Replace('\\', '/');
        string baseName = Path.GetFileName(normalized);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            return null;
        }

        // Hostile/invalid names collapse to null so callers fall back to a generated name.
        if (baseName.IndexOfAny(InvalidFileNameChars) >= 0 || ContainsControlChar(baseName))
        {
            return null;
        }

        // Windows rejects trailing dots/spaces on file names.
        baseName = baseName.TrimEnd(' ', '.');
        if (string.IsNullOrWhiteSpace(baseName))
        {
            return null;
        }

        if (ReservedDeviceNames.Contains(Path.GetFileNameWithoutExtension(baseName)))
        {
            return null;
        }

        return baseName;
    }

    private static bool ContainsControlChar(string value)
    {
        foreach (var ch in value)
        {
            if (char.IsControl(ch))
            {
                return true;
            }
        }
        return false;
    }

    public DomainResult<MediaAttachmentDto> PrepareInlineAttachment(
        BlobId blobId,
        string? originalFileName,
        string contentType,
        ReadOnlyMemory<byte> inlineBytes,
        int? width = null,
        int? height = null,
        byte[]? waveform = null)
    {
        if (inlineBytes.Length > MaxAttachmentBytes)
        {
            return DomainResult<MediaAttachmentDto>.Failure(new DomainError(
                "ATTACHMENT_TOO_LARGE", "Attachment exceeds maximum size limit of 50 MB."));
        }

        if (inlineBytes.Length > InlineThresholdBytes)
        {
            return DomainResult<MediaAttachmentDto>.Failure(new DomainError(
                "INLINE_THRESHOLD_EXCEEDED",
                $"Inline attachments cannot exceed {InlineThresholdBytes} bytes (32 KB). Use out-of-band blob storage instead."));
        }

        var sanitizedFileName = SanitizeMediaFileName(originalFileName, contentType);

        var attachment = new MediaAttachmentDto(
            blobId,
            sanitizedFileName,
            contentType,
            inlineBytes.Length,
            width,
            height,
            waveform,
            inlineBytes);

        return DomainResult<MediaAttachmentDto>.Success(attachment);
    }

    public async ValueTask<DomainResult<MediaAttachmentDto>> UploadOutOfBandAttachmentAsync(
        Stream plaintextStream,
        long byteSize,
        ChannelId channelId,
        string? originalFileName,
        string contentType,
        int? width = null,
        int? height = null,
        byte[]? waveform = null,
        TimeSpan? timeToLive = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plaintextStream);

        if (byteSize <= 0)
        {
            return DomainResult<MediaAttachmentDto>.Failure(new DomainError(
                "INVALID_ATTACHMENT_SIZE", "Attachment size must be positive."));
        }

        if (byteSize > MaxAttachmentBytes)
        {
            return DomainResult<MediaAttachmentDto>.Failure(new DomainError(
                "ATTACHMENT_TOO_LARGE", "Attachment exceeds maximum size limit of 50 MB."));
        }

        var uploadRequest = new BlobUploadRequest(
            plaintextStream,
            contentType,
            byteSize,
            channelId,
            TimeToLive: timeToLive,
            Waveform: waveform,
            Width: width,
            Height: height);

        var uploadResult = await _blobStorage.UploadBlobAsync(uploadRequest, ct: ct).ConfigureAwait(false);
        if (uploadResult.IsFailure)
        {
            return DomainResult<MediaAttachmentDto>.Failure(uploadResult.Error);
        }

        var sanitizedFileName = SanitizeMediaFileName(originalFileName, contentType);
        var attachment = MediaAttachmentDto.FromOutOfBand(uploadResult.Value.Reference, sanitizedFileName);

        return DomainResult<MediaAttachmentDto>.Success(attachment);
    }

    public async ValueTask<DomainResult<BlobDownloadResult>> DownloadOutOfBandAttachmentAsync(
        MediaAttachmentDto attachment,
        PublicIdentityId? remotePeerId = null,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(attachment);

        if (attachment.OutOfBandReference is null)
        {
            return DomainResult<BlobDownloadResult>.Failure(new DomainError(
                "MISSING_BLOB_REFERENCE", "Attachment does not contain an out-of-band blob reference."));
        }

        var downloadRequest = new BlobDownloadRequest(attachment.OutOfBandReference, remotePeerId);
        return await _blobStorage.DownloadBlobAsync(downloadRequest, progress, ct).ConfigureAwait(false);
    }

    public async ValueTask PurgeLocalAttachmentBlobsAsync(
        IEnumerable<MediaAttachmentDto>? attachments,
        CancellationToken ct = default)
    {
        if (attachments is null)
        {
            return;
        }

        foreach (var attachment in attachments)
        {
            if (!string.IsNullOrWhiteSpace(attachment.BlobId.HexDigest))
            {
                await _blobStorage.DeleteLocalCacheAsync(attachment.BlobId, ct).ConfigureAwait(false);
            }
        }
    }
}
