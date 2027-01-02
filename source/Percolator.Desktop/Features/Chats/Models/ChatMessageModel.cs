// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Models;

using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

/// <summary>
/// Observable presentation model representing a chat message in the UI ([INV-DESKTOP-PRESENTATION-MODELS]).
/// Supports disappearing message expiration countdown, emoji reactions, and delivery status updates.
/// </summary>
public sealed partial class ChatMessageModel : ObservableObject
{
    public PayloadId Id { get; }
    public ChannelId ChannelId { get; }
    public PublicIdentityId AuthorId { get; }
    public DateTimeOffset TimestampUtc { get; }
    public bool IsOutgoing { get; }

    [ObservableProperty]
    private string _authorDisplayName;

    /// <summary>Author-published PNG avatar; null falls back to identicon rendering ([UISS-002]).</summary>
    [ObservableProperty]
    private byte[]? _avatarBytes;

    [ObservableProperty]
    private string _content;

    [ObservableProperty]
    private MessageDeliveryStatus _deliveryStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayContent))]
    private bool _isTombstone;

    [ObservableProperty]
    private DateTimeOffset? _expiresAtUtc;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayContent))]
    private bool _isExpired;

    [ObservableProperty]
    private string? _expirationRemainingText;

    [ObservableProperty]
    private IReadOnlyList<ReactionGroupModel> _reactions = Array.Empty<ReactionGroupModel>();

    [ObservableProperty]
    private IReadOnlyList<string> _attachmentFileNames = Array.Empty<string>();

    /// <summary>Rich attachment cards for the click-to-download UI (F1 attachment slot).</summary>
    [ObservableProperty]
    private IReadOnlyList<ChatAttachmentModel> _attachments = Array.Empty<ChatAttachmentModel>();

    /// <summary>UTC instant the message was last edited; null when never edited (:edited pseudo-class).</summary>
    [ObservableProperty]
    private DateTimeOffset? _editedAtUtc;

    /// <summary>Reply quote-card preview; null when the message is not a reply (F1 reply slot).</summary>
    [ObservableProperty]
    private ReplyPreviewModel? _replyPreview;

    /// <summary>Link-preview card metadata; null when none (F1 preview slot, never auto-fetched).</summary>
    [ObservableProperty]
    private LinkPreviewModel? _linkPreview;

    /// <summary>Reason text for a failed optimistic send (:failed pseudo-class + retry tooltip).</summary>
    [ObservableProperty]
    private string? _failedSendReason;

    /// <summary>
    /// Authoritative ordering instant (relay receive time for inbound, send time for outbound;
    /// matches <c>ChatMessageReadModel.ReceivedAtUnixMs ?? TimestampUnixMs</c>) used by sorted-insert.
    /// </summary>
    public DateTimeOffset OrderingTimestampUtc { get; }

    /// <summary>Relay receive instant for inbound messages; null when unknown/local.</summary>
    public DateTimeOffset? ReceivedAtUtc { get; }

    /// <summary>True once the message has been edited at least once.</summary>
    public bool IsEdited => EditedAtUtc.HasValue;

    /// <summary>
    /// True when this message opens a sender group (shows avatar + author name). Mutable —
    /// recomputed at the end of every message-list reload because in-place tombstoning can
    /// force a later message to grow a header.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsContinuation))]
    private bool _showAuthorHeader = true;

    /// <summary>True when this message continues the previous sender's group (tight row margin).</summary>
    public bool IsContinuation => !ShowAuthorHeader;

    /// <summary>Direct (1-to-1) conversation — the author-name header is redundant with the
    /// chat header, so the bubble hides it via the <c>:dm</c> pseudo-class.</summary>
    [ObservableProperty]
    private bool _isDirectMessage;

    public string DisplayContent => IsTombstone || IsExpired
        ? "This message was deleted"
        : Content;

    public ChatMessageModel(
        PayloadId id,
        ChannelId channelId,
        PublicIdentityId authorId,
        string authorDisplayName,
        string content,
        DateTimeOffset timestampUtc,
        bool isOutgoing,
        MessageDeliveryStatus deliveryStatus = MessageDeliveryStatus.Sent,
        bool isTombstone = false,
        DateTimeOffset? expiresAtUtc = null,
        IReadOnlyList<ReactionGroupModel>? reactions = null,
        IReadOnlyList<string>? attachmentFileNames = null,
        byte[]? avatarBytes = null,
        IReadOnlyList<ChatAttachmentModel>? attachments = null,
        DateTimeOffset? editedAtUtc = null,
        ReplyPreviewModel? replyPreview = null,
        LinkPreviewModel? linkPreview = null,
        DateTimeOffset? receivedAtUtc = null)
    {
        Id = id;
        ChannelId = channelId;
        AuthorId = authorId;
        _authorDisplayName = string.IsNullOrWhiteSpace(authorDisplayName)
            ? $"Peer {authorId.Value:N}"[..12]
            : authorDisplayName;
        _avatarBytes = avatarBytes;
        _content = content;
        TimestampUtc = timestampUtc;
        IsOutgoing = isOutgoing;
        _deliveryStatus = deliveryStatus;
        _isTombstone = isTombstone;
        _expiresAtUtc = expiresAtUtc;
        _reactions = reactions ?? Array.Empty<ReactionGroupModel>();
        _attachmentFileNames = attachmentFileNames ?? Array.Empty<string>();
        _attachments = attachments ?? Array.Empty<ChatAttachmentModel>();
        _editedAtUtc = editedAtUtc;
        _replyPreview = replyPreview;
        _linkPreview = linkPreview;
        ReceivedAtUtc = receivedAtUtc;
        OrderingTimestampUtc = receivedAtUtc ?? timestampUtc;
    }

    /// <summary>
    /// Evaluates message expiration against the current virtualized time.
    /// Updates <see cref="IsExpired"/> and <see cref="ExpirationRemainingText"/> accordingly.
    /// </summary>
    public void UpdateExpiration(DateTimeOffset nowUtc)
    {
        if (ExpiresAtUtc == null || IsTombstone || IsExpired)
        {
            ExpirationRemainingText = null;
            return;
        }

        var remaining = ExpiresAtUtc.Value - nowUtc;
        if (remaining <= TimeSpan.Zero)
        {
            IsExpired = true;
            IsTombstone = true;
            ExpirationRemainingText = null;
        }
        else if (remaining.TotalHours >= 24)
        {
            ExpirationRemainingText = $"{(int)remaining.TotalDays}d";
        }
        else if (remaining.TotalMinutes >= 60)
        {
            ExpirationRemainingText = $"{(int)remaining.TotalHours}h";
        }
        else if (remaining.TotalSeconds >= 60)
        {
            ExpirationRemainingText = $"{(int)remaining.TotalMinutes}m";
        }
        else
        {
            ExpirationRemainingText = $"{(int)remaining.TotalSeconds}s";
        }
    }

    /// <summary>
    /// Produces an immutable snapshot for thread-safe caching and export ([INV-DESKTOP-PRESENTATION-MODELS]).
    /// </summary>
    public ChatMessageSnapshot ToSnapshot()
    {
        return new ChatMessageSnapshot(
            Id,
            ChannelId,
            AuthorId,
            AuthorDisplayName,
            Content,
            TimestampUtc,
            IsOutgoing,
            DeliveryStatus,
            IsTombstone || IsExpired,
            ExpiresAtUtc,
            Reactions.ToList(),
            AttachmentFileNames.ToList(),
            Attachments.ToList(),
            EditedAtUtc,
            ReplyPreview,
            LinkPreview,
            ReceivedAtUtc,
            FailedSendReason);
    }
}
