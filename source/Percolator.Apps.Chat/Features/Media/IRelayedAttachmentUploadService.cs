using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Media;

/// <summary>
/// Composable outbound workflow for relayed (encrypted-blob) chat attachments:
/// stage → sanitize metadata → chunk → encrypt → upload via <see cref="IBlobStorageService"/>
/// → produce a <see cref="MediaAttachmentDto"/> attachable to <c>SendMessageCommand</c>.
/// Also exposes the shared click-to-download helper used by the attachment card.
/// </summary>
public interface IRelayedAttachmentUploadService
{
    /// <summary>Max attachment size enforced before upload, for picker/UI pre-validation.</summary>
    long MaxAttachmentBytes { get; }

    /// <summary>Blob TTL applied to uploads that do not specify their own.</summary>
    TimeSpan DefaultBlobTimeToLive { get; }

    /// <summary>
    /// Sanitizes and uploads a single staged attachment, returning the DTO to attach.
    /// </summary>
    ValueTask<DomainResult<MediaAttachmentDto>> UploadAsync(
        RelayedAttachmentSource source,
        ChannelId channelId,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>
    /// Uploads a batch of attachments sequentially. A single failure is reported in its
    /// <see cref="RelayedAttachmentOutcome"/> and never aborts the remaining uploads.
    /// </summary>
    ValueTask<RelayedAttachmentBatchResult> UploadManyAsync(
        IReadOnlyList<RelayedAttachmentSource> sources,
        ChannelId channelId,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>
    /// Shared click-to-download helper: fetches, verifies, and decrypts an out-of-band
    /// attachment through <see cref="IBlobStorageService"/> (attachment card → Save As).
    /// </summary>
    ValueTask<DomainResult<BlobDownloadResult>> DownloadAsync(
        MediaAttachmentDto attachment,
        PublicIdentityId? remotePeerId = null,
        IProgress<TransferProgress>? progress = null,
        CancellationToken ct = default);
}
