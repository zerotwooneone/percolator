namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ObservableCollections;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using R3;

internal sealed class FakeConversationStateService : IConversationStateService
{
    private readonly ObservableList<ConversationSummaryModel> _list = new();
    private readonly ISynchronizedView<ConversationSummaryModel, ConversationSummaryModel> _view;

    public FakeConversationStateService()
    {
        _view = _list.CreateView(x => x);
    }

    public ISynchronizedView<ConversationSummaryModel, ConversationSummaryModel> Conversations => _view;
    public ObservableList<ConversationSummaryModel> BackingList => _list;

    public List<OutboundPendingConnectionModel> StagedPending { get; } = new();
    public List<(PublicIdentityId PeerId, string DisplayName, ChannelId? ChannelId)> RegisteredDirect { get; } = new();
    public List<PublicIdentityId> CancelledRequests { get; } = new();

    public Task LoadConversationsForPersonaAsync(PublicIdentityId personaId, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    public void StagePendingOutbound(OutboundPendingConnectionModel model)
    {
        StagedPending.Add(model);
        var summary = new ConversationSummaryModel(
            conversationId: null,
            peerOrGroupId: model.PeerId,
            displayName: model.DisplayName,
            kind: ConversationChannelKind.Direct,
            routeType: ConversationRouteType.Relayed,
            relayId: model.RelayIdentityId,
            lastMessageSnippet: "Waiting for peer to come online...",
            lastActivityUtc: model.InitiatedAtUtc,
            unreadCount: 0,
            isPendingOutbound: true,
            deliveryStatus: ConversationDeliveryStatus.Pending);
        _list.Add(summary);
    }

    public void CancelOutboundRequest(PublicIdentityId peerId)
    {
        CancelledRequests.Add(peerId);
        var existing = _list.FirstOrDefault(c => c.PeerOrGroupId == peerId);
        if (existing != null) _list.Remove(existing);
    }

    public bool IsPending(PublicIdentityId peerId)
    {
        return _list.Any(c => c.PeerOrGroupId == peerId && c.IsPendingOutbound);
    }

    public void RegisterDirectConversation(PublicIdentityId peerId, string displayName, ChannelId? channelId = null)
    {
        RegisteredDirect.Add((peerId, displayName, channelId));
        var existing = _list.FirstOrDefault(c => c.PeerOrGroupId == peerId);
        if (existing != null)
        {
            existing.DisplayName = displayName;
            existing.IsPendingOutbound = false;
            existing.DeliveryStatus = ConversationDeliveryStatus.Connected;
        }
        else
        {
            _list.Add(new ConversationSummaryModel(
                channelId ?? ChannelId.New(),
                peerId,
                displayName,
                ConversationChannelKind.Direct,
                ConversationRouteType.Relayed,
                relayId: null,
                lastMessageSnippet: "Direct peer connection active.",
                lastActivityUtc: DateTimeOffset.UtcNow,
                unreadCount: 0,
                isPendingOutbound: false,
                deliveryStatus: ConversationDeliveryStatus.Connected));
        }
    }

    public void RegisterRelayedConversation(
        ChannelId channelId,
        string displayName,
        PublicIdentityId relayId,
        bool isGroup = false)
    {
        var existing = _list.FirstOrDefault(c => c.ConversationId == channelId);
        if (existing != null)
        {
            existing.DisplayName = displayName;
        }
        else
        {
            _list.Add(new ConversationSummaryModel(
                channelId,
                relayId,
                displayName,
                isGroup ? ConversationChannelKind.Group : ConversationChannelKind.Direct,
                ConversationRouteType.Relayed,
                relayId: relayId,
                lastMessageSnippet: isGroup ? "Group created." : "Relayed connection active.",
                lastActivityUtc: DateTimeOffset.UtcNow,
                unreadCount: 0,
                isPendingOutbound: false,
                deliveryStatus: ConversationDeliveryStatus.Connected));
        }
    }

    public void SimulateConnectionSuccess(OutboundPendingConnectionModel model)
    {
        var match = _list.FirstOrDefault(c => c.PeerOrGroupId == model.PeerId);
        if (match != null)
        {
            match.IsPendingOutbound = false;
            match.DeliveryStatus = ConversationDeliveryStatus.Connected;
        }
    }

    public void Dispose()
    {
        _view.Dispose();
    }
}
