// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Models;

using System;
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

/// <summary>
/// Render-ready summary of the message a reply points to (F1 quote card).
/// </summary>
public sealed record ReplyPreviewModel(
    PayloadId ParentPayloadId,
    PublicIdentityId ParentAuthorId,
    string ParentAuthorDisplayName,
    string Snippet);

/// <summary>
/// Link-preview card metadata. Thumbnails stay on-demand: the bubble shows a
/// placeholder card and never fetches on render (no passive network traffic).
/// </summary>
public sealed record LinkPreviewModel(
    string Title,
    string Description,
    string CanonicalUrl,
    bool HasThumbnail);

/// <summary>
/// Attachment card model: the wire DTO plus display helpers for the
/// click-to-download card.
/// </summary>
public sealed record ChatAttachmentModel(MediaAttachmentDto Attachment)
{
    public string FileName => Attachment.FileName ?? "attachment";
    public string MimeType => Attachment.ContentType;
    public long SizeBytes => Attachment.ByteSize;

    public string SizeText => SizeBytes switch
    {
        >= 1_048_576 => $"{SizeBytes / 1_048_576d:0.#} MB",
        >= 1_024 => $"{SizeBytes / 1_024d:0.#} KB",
        _ => $"{SizeBytes} B"
    };

    /// <summary>True when the payload requires an out-of-band blob fetch (vs. inline bytes).</summary>
    public bool RequiresDownload => Attachment.OutOfBandReference is not null;
}

/// <summary>
/// Composer attachment-strip chip: a staged file awaiting upload on send.
/// </summary>
public sealed record PendingAttachmentModel(RelayedAttachmentSource Source)
{
    public string FileName => Source.FileName ?? "attachment";
    public string ContentType => Source.ContentType;
    public string SizeText => Source.ContentStream.CanSeek
        ? Source.ContentStream.Length switch
        {
            >= 1_048_576 => $"{Source.ContentStream.Length / 1_048_576d:0.#} MB",
            >= 1_024 => $"{Source.ContentStream.Length / 1_024d:0.#} KB",
            _ => $"{Source.ContentStream.Length} B"
        }
        : string.Empty;
}
