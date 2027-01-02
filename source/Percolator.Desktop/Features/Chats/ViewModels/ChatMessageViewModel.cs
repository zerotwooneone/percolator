// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.ViewModels;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

/// <summary>
/// Callback surface the host (<see cref="ChatViewModel"/>) supplies for bubble commands.
/// All delegates are optional so the VM degrades gracefully while features wire in.
/// </summary>
public sealed record ChatMessageActions(
    /// <summary>Toggle a reaction on/off (A1): add when absent, remove when already reacted.</summary>
    Func<ChatMessageViewModel, Emoji, Task>? OnToggleReaction = null,
    /// <summary>Begin a reply to this message (composer context banner).</summary>
    Func<ChatMessageViewModel, Task>? OnReply = null,
    /// <summary>Begin editing this message (own outgoing only).</summary>
    Func<ChatMessageViewModel, Task>? OnEdit = null,
    /// <summary>Copy message content to the clipboard.</summary>
    Func<ChatMessageViewModel, Task>? OnCopy = null,
    /// <summary>Retry a failed optimistic send.</summary>
    Func<ChatMessageViewModel, Task>? OnRetrySend = null,
    /// <summary>Click-to-download an attachment card (fetch + decrypt + Save As).</summary>
    Func<ChatMessageViewModel, ChatAttachmentModel, Task>? OnDownloadAttachment = null,
    /// <summary>Scroll to / flash the replied-to parent message.</summary>
    Func<ChatMessageViewModel, Task>? OnJumpToReplyTarget = null,
    /// <summary>Delete (tombstone) this message.</summary>
    Func<ChatMessageViewModel, Task>? OnDelete = null);

/// <summary>
/// Presentation ViewModel representing an individual chat message bubble in <see cref="ChatView"/> ([INV-DESKTOP-PRESENTATION-MODELS], [VM-001]).
/// Implements <see cref="IChatTranscriptItem"/> directly so message rows reach
/// <see cref="ChatMessageBubble"/> as the exact type its ControlTheme casts DataContext to —
/// a wrapper row + <c>DataContext="{Binding Message}"</c> unwrap let the theme's compiled
/// bindings transiently see the row and throw <see cref="InvalidCastException"/>.
/// </summary>
public sealed partial class ChatMessageViewModel : ViewModelBase, IChatTranscriptItem
{
    private readonly Func<ChatMessageViewModel, Emoji, Task>? _onAddReaction;
    private readonly ChatMessageActions _actions;

    public ChatMessageModel Model { get; }

    public PayloadId Id => Model.Id;
    public ChannelId ChannelId => Model.ChannelId;
    public PublicIdentityId AuthorId => Model.AuthorId;
    public string AuthorDisplayName => Model.AuthorDisplayName;
    public byte[]? AvatarBytes => Model.AvatarBytes;
    public DateTimeOffset TimestampUtc => Model.TimestampUtc;
    public DateTimeOffset OrderingTimestampUtc => Model.OrderingTimestampUtc;
    public DateTimeOffset? ReceivedAtUtc => Model.ReceivedAtUtc;
    public bool IsOutgoing => Model.IsOutgoing;

    public string DisplayContent => Model.DisplayContent;
    public MessageDeliveryStatus DeliveryStatus => Model.DeliveryStatus;

    /// <summary>
    /// Delivery status capped for display: when the local user withholds read receipts
    /// (mutual reciprocity, A2), peer Read ticks are hidden and the status tops out at Delivered.
    /// </summary>
    public MessageDeliveryStatus EffectiveDeliveryStatus =>
        CapReadAtDelivered && DeliveryStatus == MessageDeliveryStatus.Read
            ? MessageDeliveryStatus.Delivered
            : DeliveryStatus;

    /// <summary>Mutual-reciprocity cap — set when <c>ReadReceiptPreference</c> is DoNotSend.</summary>
    public bool CapReadAtDelivered { get; private set; }

    /// <summary>Post-construction reciprocity update (host loads the preference lazily); re-raises the capped status.</summary>
    public void ApplyReadReceiptCap(bool capped)
    {
        if (CapReadAtDelivered == capped)
        {
            return;
        }

        CapReadAtDelivered = capped;
        OnPropertyChanged(nameof(EffectiveDeliveryStatus));
    }

    public bool IsTombstone => Model.IsTombstone;
    public bool IsExpired => Model.IsExpired;
    public bool IsEdited => Model.IsEdited;
    public DateTimeOffset? EditedAtUtc => Model.EditedAtUtc;
    public string? ExpirationRemainingText => Model.ExpirationRemainingText;
    public IReadOnlyList<ReactionGroupModel> Reactions => Model.Reactions;
    public IReadOnlyList<string> AttachmentFileNames => Model.AttachmentFileNames;
    public IReadOnlyList<ChatAttachmentModel> Attachments => Model.Attachments;
    public ReplyPreviewModel? ReplyPreview => Model.ReplyPreview;
    public LinkPreviewModel? LinkPreview => Model.LinkPreview;
    public string? FailedSendReason => Model.FailedSendReason;
    public bool HasAttachments => Model.AttachmentFileNames.Count > 0 || Model.Attachments.Count > 0;
    public bool HasReactions => Model.Reactions.Count > 0;
    public bool HasReplyPreview => Model.ReplyPreview is not null;
    public bool HasLinkPreview => Model.LinkPreview is not null;
    public bool IsSending => Model.DeliveryStatus == MessageDeliveryStatus.Sending;
    public bool IsFailed => Model.DeliveryStatus == MessageDeliveryStatus.Failed;
    public bool ShowAuthorHeader => Model.ShowAuthorHeader;
    public bool IsContinuation => Model.IsContinuation;

    /// <summary>Direct conversation — the bubble hides the author-name header via <c>:dm</c>.</summary>
    public bool IsDirectMessage => Model.IsDirectMessage;

    public string FormattedTime => TimestampUtc.ToLocalTime().ToString("t");

    public ChatMessageViewModel(
        ChatMessageModel model,
        Func<ChatMessageViewModel, Emoji, Task>? onAddReaction = null,
        Func<ChatMessageViewModel, Task>? onDeleteMessage = null,
        ChatMessageActions? actions = null,
        bool capReadAtDelivered = false)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _onAddReaction = onAddReaction;
        _actions = actions ?? new ChatMessageActions(OnDelete: onDeleteMessage);
        CapReadAtDelivered = capReadAtDelivered;

        Model.PropertyChanged += OnModelPropertyChanged;
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatMessageModel.Content) ||
            e.PropertyName == nameof(ChatMessageModel.DisplayContent) ||
            e.PropertyName == nameof(ChatMessageModel.IsTombstone) ||
            e.PropertyName == nameof(ChatMessageModel.IsExpired))
        {
            OnPropertyChanged(nameof(DisplayContent));
            OnPropertyChanged(nameof(IsTombstone));
            OnPropertyChanged(nameof(IsExpired));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.DeliveryStatus))
        {
            OnPropertyChanged(nameof(DeliveryStatus));
            OnPropertyChanged(nameof(EffectiveDeliveryStatus));
            OnPropertyChanged(nameof(IsSending));
            OnPropertyChanged(nameof(IsFailed));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.ExpirationRemainingText))
        {
            OnPropertyChanged(nameof(ExpirationRemainingText));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.Reactions))
        {
            OnPropertyChanged(nameof(Reactions));
            OnPropertyChanged(nameof(HasReactions));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.AttachmentFileNames) ||
                 e.PropertyName == nameof(ChatMessageModel.Attachments))
        {
            OnPropertyChanged(nameof(AttachmentFileNames));
            OnPropertyChanged(nameof(Attachments));
            OnPropertyChanged(nameof(HasAttachments));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.AuthorDisplayName))
        {
            OnPropertyChanged(nameof(AuthorDisplayName));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.AvatarBytes))
        {
            OnPropertyChanged(nameof(AvatarBytes));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.ShowAuthorHeader))
        {
            OnPropertyChanged(nameof(ShowAuthorHeader));
            OnPropertyChanged(nameof(IsContinuation));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.IsDirectMessage))
        {
            OnPropertyChanged(nameof(IsDirectMessage));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.EditedAtUtc))
        {
            OnPropertyChanged(nameof(IsEdited));
            OnPropertyChanged(nameof(EditedAtUtc));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.ReplyPreview))
        {
            OnPropertyChanged(nameof(ReplyPreview));
            OnPropertyChanged(nameof(HasReplyPreview));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.LinkPreview))
        {
            OnPropertyChanged(nameof(LinkPreview));
            OnPropertyChanged(nameof(HasLinkPreview));
        }
        else if (e.PropertyName == nameof(ChatMessageModel.FailedSendReason))
        {
            OnPropertyChanged(nameof(FailedSendReason));
        }
    }

    /// <summary>Toggle: remove the reaction when the local user already reacted, else add (A1).</summary>
    [RelayCommand]
    private async Task ToggleReactionAsync(Emoji emoji)
    {
        if (_actions.OnToggleReaction is not null)
        {
            await _actions.OnToggleReaction(this, emoji);
        }
        else if (_onAddReaction is not null)
        {
            await _onAddReaction(this, emoji);
        }
    }

    /// <summary>Legacy add-only path kept for the old flyout binding; prefer ToggleReaction.</summary>
    [RelayCommand]
    private async Task AddReactionAsync(string emojiText)
    {
        if (!string.IsNullOrWhiteSpace(emojiText))
        {
            var emojiResult = Emoji.Create(emojiText);
            if (emojiResult.IsSuccess)
            {
                if (_actions.OnToggleReaction is not null)
                {
                    await _actions.OnToggleReaction(this, emojiResult.Value!);
                }
                else if (_onAddReaction is not null)
                {
                    await _onAddReaction(this, emojiResult.Value!);
                }
            }
        }
    }

    [RelayCommand]
    private async Task ReplyAsync()
    {
        if (_actions.OnReply is not null)
        {
            await _actions.OnReply(this);
        }
    }

    [RelayCommand]
    private async Task EditAsync()
    {
        if (_actions.OnEdit is not null)
        {
            await _actions.OnEdit(this);
        }
    }

    [RelayCommand]
    private async Task CopyAsync()
    {
        if (_actions.OnCopy is not null)
        {
            await _actions.OnCopy(this);
        }
    }

    [RelayCommand]
    private async Task RetrySendAsync()
    {
        if (_actions.OnRetrySend is not null)
        {
            await _actions.OnRetrySend(this);
        }
    }

    [RelayCommand]
    private async Task DownloadAttachmentAsync(ChatAttachmentModel attachment)
    {
        if (attachment is not null && _actions.OnDownloadAttachment is not null)
        {
            await _actions.OnDownloadAttachment(this, attachment);
        }
    }

    [RelayCommand]
    private async Task JumpToReplyTargetAsync()
    {
        if (_actions.OnJumpToReplyTarget is not null)
        {
            await _actions.OnJumpToReplyTarget(this);
        }
    }

    [RelayCommand]
    private async Task DeleteMessageAsync()
    {
        if (_actions.OnDelete is not null)
        {
            await _actions.OnDelete(this);
        }
    }

    protected override void DisposeCore()
    {
        Model.PropertyChanged -= OnModelPropertyChanged;
        base.DisposeCore();
    }
}
