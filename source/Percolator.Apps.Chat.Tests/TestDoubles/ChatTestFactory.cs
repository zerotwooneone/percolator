using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

public static class ChatTestFactory
{
    public static readonly PublicIdentityId AliceId = PublicIdentityId.New();
    public static readonly DeviceId AliceDeviceId = DeviceId.Primary;

    public static readonly PublicIdentityId BobId = PublicIdentityId.New();
    public static readonly DeviceId BobDeviceId = DeviceId.Primary;

    /// <summary>Default relay anchor — outbound paths reject channels without one.</summary>
    public static readonly RelayEndpoint DefaultRelayEndpoint = RelayEndpoint.Parse("127.0.0.1:5100");
    public static readonly PublicIdentityId DefaultRelayIdentityId = PublicIdentityId.New();

    public static DirectChannel CreateDirectChannel(
        IDateTimeProvider timeProvider,
        ChannelId? channelId = null,
        PublicIdentityId? ownerId = null,
        PublicIdentityId? peerId = null,
        bool anchorRelay = true,
        RelayEndpoint? relayEndpoint = null,
        PublicIdentityId? relayIdentityId = null)
    {
        var id = channelId ?? ChannelId.New();
        var owner = ownerId ?? AliceId;
        var peer = peerId ?? BobId;
        return DirectChannel.Create(
            id,
            owner,
            peer,
            timeProvider,
            relayEndpoint: anchorRelay ? (relayEndpoint ?? DefaultRelayEndpoint) : null,
            relayIdentityId: anchorRelay ? (relayIdentityId ?? DefaultRelayIdentityId) : null).Value;
    }

    public static GroupChannel CreateGroupChannel(
        IDateTimeProvider timeProvider,
        ChannelId? channelId = null,
        PublicIdentityId? creatorId = null,
        string name = "Test Group",
        IReadOnlyList<PublicIdentityId>? activeMembers = null,
        bool anchorRelay = true,
        RelayEndpoint? relayEndpoint = null,
        PublicIdentityId? relayIdentityId = null)
    {
        var id = channelId ?? ChannelId.New();
        var creator = creatorId ?? AliceId;
        var group = GroupChannel.CreateGenesis(
            id,
            creator,
            name,
            timeProvider,
            initialInvitees: activeMembers,
            relayEndpoint: anchorRelay ? (relayEndpoint ?? DefaultRelayEndpoint) : null,
            relayIdentityId: anchorRelay ? (relayIdentityId ?? DefaultRelayIdentityId) : null).Value!;

        if (activeMembers is not null)
        {
            foreach (var member in activeMembers)
            {
                var promoteResult = group.PromotePendingMember(member, timeProvider);
                if (promoteResult.IsFailure)
                {
                    throw new InvalidOperationException($"Factory failed to promote member: {promoteResult.Error!.Description}");
                }
            }
        }

        return group;
    }

    public static SendMessageCommand CreateSendMessageCommand(
        ChannelId? channelId = null,
        PublicIdentityId? authorId = null,
        PublicIdentityId? recipientId = null,
        string content = "Hello, world!",
        IReadOnlyList<MentionDto>? mentions = null,
        ReplyContextDto? replyContext = null,
        LinkPreviewDto? linkPreview = null,
        IReadOnlyList<MediaAttachmentDto>? attachments = null)
    {
        return new SendMessageCommand(
            channelId ?? ChannelId.New(),
            authorId ?? AliceId,
            recipientId ?? BobId,
            BobDeviceId,
            DeliveryRoute.RelayedOneToOne,
            content,
            mentions,
            replyContext,
            linkPreview,
            attachments);
    }
}
