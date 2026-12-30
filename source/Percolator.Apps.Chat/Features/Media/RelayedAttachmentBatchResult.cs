namespace Percolator.Apps.Chat.Features.Media;

/// <summary>
/// Aggregate result of a multi-attachment upload. Partial failure is a first-class
/// outcome: successful attachments stay attachable while failures surface per item.
/// </summary>
public sealed record RelayedAttachmentBatchResult(
    IReadOnlyList<RelayedAttachmentOutcome> Outcomes)
{
    /// <summary>True when every attachment in the batch uploaded successfully.</summary>
    public bool AllSucceeded => Outcomes.All(o => o.IsSuccess);

    /// <summary>Successful attachments in original order, ready for <c>SendMessageCommand.Attachments</c>.</summary>
    public IReadOnlyList<MediaAttachmentDto> Attachments =>
        Outcomes.Where(o => o.IsSuccess).Select(o => o.Result.Value).ToList();

    /// <summary>Failed outcomes in original order, for per-item UI reporting/retry.</summary>
    public IReadOnlyList<RelayedAttachmentOutcome> Failures =>
        Outcomes.Where(o => !o.IsSuccess).ToList();
}
