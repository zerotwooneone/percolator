using Percolator.Domain.Common;

namespace Percolator.Apps.Chat.Features.Media;

/// <summary>
/// Per-attachment upload outcome inside a batch. A failed item carries its
/// <see cref="DomainError"/> here without aborting sibling uploads.
/// </summary>
public sealed record RelayedAttachmentOutcome(
    /// <summary>Zero-based position of the source in the batch request.</summary>
    int Index,
    /// <summary>Original (pre-sanitization) file name, for UI failure reporting.</summary>
    string? FileName,
    /// <summary>Upload result for this attachment.</summary>
    DomainResult<MediaAttachmentDto> Result)
{
    public bool IsSuccess => Result.IsSuccess;
}
