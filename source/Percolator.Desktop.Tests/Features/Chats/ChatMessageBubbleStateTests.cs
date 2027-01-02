namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Desktop.Features.Chats.Controls;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

/// <summary>
/// Pure-state tests for <see cref="ChatMessageBubbleState.Derive"/> — the F1 pseudo-class
/// derivation driving the ControlTheme's <c>:outgoing/:incoming/:continuation/:tombstone/
/// :failed/:sending/:edited/:has-reactions</c> selectors. No headless window required.
/// </summary>
[TestFixture]
public sealed class ChatMessageBubbleStateTests
{
    private static ChatMessageViewModel NewVm(
        bool isOutgoing = false,
        MessageDeliveryStatus status = MessageDeliveryStatus.Sent,
        bool isTombstone = false,
        bool showAuthorHeader = true,
        DateTimeOffset? editedAtUtc = null,
        IReadOnlyList<ReactionGroupModel>? reactions = null,
        bool isExpired = false,
        bool isDirectMessage = false)
    {
        var model = new ChatMessageModel(
            PayloadId.New(),
            ChannelId.New(),
            PublicIdentityId.New(),
            "Alice",
            "hello",
            DateTimeOffset.UtcNow,
            isOutgoing,
            deliveryStatus: status,
            isTombstone: isTombstone,
            reactions: reactions,
            editedAtUtc: editedAtUtc)
        {
            ShowAuthorHeader = showAuthorHeader,
            IsExpired = isExpired,
            IsDirectMessage = isDirectMessage,
        };
        return new ChatMessageViewModel(model);
    }

    [Test]
    public void Derive_NullViewModel_DefaultsToIncoming()
    {
        ChatMessageBubbleState.Derive(null)
            .Should().Be(ChatBubbleVisualState.Incoming);
    }

    [Test]
    public void Derive_IncomingFirstInGroup_HasIncomingOnly()
    {
        var state = ChatMessageBubbleState.Derive(NewVm(isOutgoing: false));

        state.Should().Be(ChatBubbleVisualState.Incoming);
        state.HasFlag(ChatBubbleVisualState.Continuation).Should().BeFalse();
    }

    [Test]
    public void Derive_OutgoingMessage_HasOutgoingNotIncoming()
    {
        var state = ChatMessageBubbleState.Derive(NewVm(isOutgoing: true));

        state.HasFlag(ChatBubbleVisualState.Outgoing).Should().BeTrue();
        state.HasFlag(ChatBubbleVisualState.Incoming).Should().BeFalse();
    }

    [Test]
    public void Derive_ContinuationRow_SetsContinuationFlag()
    {
        var state = ChatMessageBubbleState.Derive(NewVm(showAuthorHeader: false));

        state.HasFlag(ChatBubbleVisualState.Continuation).Should().BeTrue();
    }

    [Test]
    public void Derive_TombstoneAndExpired_BothSetTombstoneFlag()
    {
        ChatMessageBubbleState.Derive(NewVm(isTombstone: true))
            .HasFlag(ChatBubbleVisualState.Tombstone).Should().BeTrue();
        ChatMessageBubbleState.Derive(NewVm(isExpired: true))
            .HasFlag(ChatBubbleVisualState.Tombstone).Should().BeTrue();
    }

    [Test]
    public void Derive_FailedAndSending_StatusFlags()
    {
        ChatMessageBubbleState.Derive(NewVm(isOutgoing: true, status: MessageDeliveryStatus.Failed))
            .HasFlag(ChatBubbleVisualState.Failed).Should().BeTrue();
        ChatMessageBubbleState.Derive(NewVm(isOutgoing: true, status: MessageDeliveryStatus.Sending))
            .HasFlag(ChatBubbleVisualState.Sending).Should().BeTrue();
    }

    [Test]
    public void Derive_EditedMessage_SetsEditedFlag()
    {
        ChatMessageBubbleState.Derive(NewVm(editedAtUtc: DateTimeOffset.UtcNow))
            .HasFlag(ChatBubbleVisualState.Edited).Should().BeTrue();
    }

    [Test]
    public void Derive_WithReactions_SetsHasReactionsFlag()
    {
        var emoji = Emoji.Create("👍").Value!;
        var groups = new[] { new ReactionGroupModel(emoji, 2, HasLocalUserReacted: true, ReactorNames: new[] { "You", "Alice" }) };

        ChatMessageBubbleState.Derive(NewVm(reactions: groups))
            .HasFlag(ChatBubbleVisualState.HasReactions).Should().BeTrue();
        ChatMessageBubbleState.Derive(NewVm())
            .HasFlag(ChatBubbleVisualState.HasReactions).Should().BeFalse();
    }

    [Test]
    public void Derive_CombinedFlags_Accumulate()
    {
        var state = ChatMessageBubbleState.Derive(NewVm(
            isOutgoing: true,
            status: MessageDeliveryStatus.Failed,
            showAuthorHeader: false,
            editedAtUtc: DateTimeOffset.UtcNow));

        state.HasFlag(ChatBubbleVisualState.Outgoing).Should().BeTrue();
        state.HasFlag(ChatBubbleVisualState.Failed).Should().BeTrue();
        state.HasFlag(ChatBubbleVisualState.Continuation).Should().BeTrue();
        state.HasFlag(ChatBubbleVisualState.Edited).Should().BeTrue();
    }

    [Test]
    public void Derive_DirectMessage_SetsDmFlag()
    {
        ChatMessageBubbleState.Derive(NewVm(isOutgoing: false, isDirectMessage: true))
            .HasFlag(ChatBubbleVisualState.DirectMessage).Should().BeTrue();
        ChatMessageBubbleState.Derive(NewVm(isOutgoing: false))
            .HasFlag(ChatBubbleVisualState.DirectMessage).Should().BeFalse();
    }
}
