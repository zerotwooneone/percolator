using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Percolator.Application.Channels.Events;
using Percolator.Application.Connections;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Invitations;
using Percolator.Application.Ports;
using Percolator.Application.Profiles.Events;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.IngressControl;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;
using Percolator.Simulator.Features.Topology;
using R3;

namespace Percolator.Simulator.Features.Nodes;

internal sealed class PersonaNodeFacade : IPersonaNodeFacade
{
    private readonly ISimulatedPersonaHost _personaHost;
    private readonly Subject<PersonaDomainEvent> _events = new();
    private readonly PersonaAvatarPngCache _avatarCache = new();

    public SimulatedNodeId NodeId => _personaHost.Id;
    public PublicIdentityId PublicIdentityId => _personaHost.PublicIdentityId;
    public string DisplayName => _personaHost.DisplayName;
    public byte[] IdenticonPng => _personaHost.IdenticonPng;
    public ReadOnlyReactiveProperty<bool> IsDrainActive => _personaHost.IsListening;
    public Observable<PersonaDomainEvent> Events => _events;

    public PersonaNodeFacade(ISimulatedPersonaHost personaHost)
    {
        _personaHost = personaHost ?? throw new ArgumentNullException(nameof(personaHost));

        _personaHost.IsListening.Subscribe(active =>
        {
            _events.OnNext(new PersonaDrainStateChangedEvent(PublicIdentityId, active, DateTimeOffset.UtcNow));
        });

        _personaHost.RegisterEventSubscriptions(eventSubscriber =>
        {
            eventSubscriber.Subscribe<ChannelPayloadAppendedEvent>((evt, ct) =>
            {
                _events.OnNext(new PersonaMessageReceivedEvent(PublicIdentityId, evt.ChannelId, evt.PayloadId.Value, evt.OccurredOnUtc));
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<InboundContactRequestReceivedEvent>((evt, ct) =>
            {
                if (evt.OwnerIdentityId == PublicIdentityId)
                {
                    _events.OnNext(new PersonaInboundRequestReceivedEvent(PublicIdentityId, evt.OccurredOnUtc));
                }
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<DirectChannelActivatedEvent>((evt, ct) =>
            {
                if (evt.OwnerIdentityId == PublicIdentityId)
                {
                    _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, evt.ChannelId, evt.OccurredOnUtc));
                    _events.OnNext(new PersonaCryptoStateChangedEvent(PublicIdentityId, evt.OccurredOnUtc));
                }
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<DirectChannelCreatedEvent>((evt, ct) =>
            {
                if (evt.OwnerIdentityId == PublicIdentityId)
                {
                    _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, evt.ChannelId, evt.OccurredOnUtc));
                }
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<ContactOutboundAcceptedEvent>((evt, ct) =>
            {
                if (evt.OwnerIdentityId == PublicIdentityId)
                {
                    _events.OnNext(new PersonaInboundRequestResolvedEvent(PublicIdentityId, evt.RemotePeerId, IsApproved: true, evt.OccurredOnUtc));
                    _events.OnNext(new PersonaCryptoStateChangedEvent(PublicIdentityId, evt.OccurredOnUtc));
                }
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<ContactRequestApprovedEvent>((evt, ct) =>
            {
                if (evt.OwnerIdentityId == PublicIdentityId)
                {
                    _events.OnNext(new PersonaInboundRequestResolvedEvent(PublicIdentityId, evt.RemotePeerId, IsApproved: true, evt.OccurredOnUtc));
                }
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<ContactRequestRejectedEvent>((evt, ct) =>
            {
                if (evt.OwnerIdentityId == PublicIdentityId)
                {
                    _events.OnNext(new PersonaInboundRequestResolvedEvent(PublicIdentityId, evt.RemotePeerId, IsApproved: false, evt.OccurredOnUtc));
                }
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<MailboxBindingChangedEvent>((evt, ct) =>
            {
                if (evt.OwnerIdentityId == PublicIdentityId)
                {
                    _events.OnNext(new PersonaExchangeBindingChangedEvent(PublicIdentityId, evt.RelayIdentityId, evt.Kind == MailboxBindingChangeKind.Linked, evt.OccurredOnUtc));
                }
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<GroupInvitationReceivedApplicationEvent>((evt, ct) =>
            {
                _events.OnNext(new PersonaGroupInvitationReceivedEvent(
                    PublicIdentityId,
                    evt.InvitationId.Value,
                    evt.TargetGroupChannelId,
                    evt.GroupName,
                    evt.InviterId,
                    evt.OccurredOnUtc));
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<GroupInvitationResponseReceivedApplicationEvent>((evt, ct) =>
            {
                _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, evt.TargetGroupChannelId, evt.OccurredOnUtc));
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<GroupRosterSynchronizedApplicationEvent>((evt, ct) =>
            {
                if (evt.LocalOwnerId == PublicIdentityId)
                {
                    _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, evt.ChannelId, evt.OccurredOnUtc));
                }
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<GroupMemberRemovedApplicationEvent>((evt, ct) =>
            {
                _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, evt.ChannelId, evt.OccurredOnUtc));
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<IntroductionConsentRequestedApplicationEvent>((evt, ct) =>
            {
                _events.OnNext(new PersonaIntroductionConsentRequestedEvent(PublicIdentityId, evt.ChannelId, evt.CandidatePeerId, evt.CandidateDisplayName, evt.OccurredOnUtc));
                return ValueTask.CompletedTask;
            });

            eventSubscriber.Subscribe<IntroductionConsentResolvedApplicationEvent>((evt, ct) =>
            {
                _events.OnNext(new PersonaIntroductionConsentResolvedEvent(PublicIdentityId, evt.ChannelId, evt.ResponderPeerId, evt.Allowed, evt.OccurredOnUtc));
                return ValueTask.CompletedTask;
            });
        });
    }

    public async Task SetDrainActiveAsync(bool active)
    {
        await _personaHost.SetListeningAsync(active).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LinkedExchangeReadModel>> GetLinkedExchangesAsync(CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var relayDirectory = ports.Resolve<IRelayDirectory>();
            var entries = await relayDirectory.ListAsync(ct).ConfigureAwait(false);

            var list = new List<LinkedExchangeReadModel>();
            foreach (var entry in entries)
            {
                var isBound = entry.LinkedOwnerIdentityIds.Contains(PublicIdentityId);
                list.Add(new LinkedExchangeReadModel(
                    entry.RelayIdentityId,
                    entry.Endpoint,
                    Convert.ToHexString(PublicIdentityId.ToByteArray()),
                    IsDrainStreamActive: isBound && _personaHost.IsListening.CurrentValue,
                    PendingEnvelopeCount: 0));
            }

            return list;
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> LinkExchangeAsync(RelayEndpoint endpoint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var linkWorkflow = ports.Resolve<Percolator.Application.Delivery.IRelayLinkWorkflow>();
            var linkResult = await linkWorkflow
                .LinkAndBootstrapRemoteRelayAsync(PublicIdentityId, DeviceId.Primary, endpoint, 20u, ct: ct)
                .ConfigureAwait(false);
            if (linkResult.IsFailure)
            {
                return DomainResult.Failure(linkResult.Error);
            }

            var publishResult = await _personaHost.PublishProfileAsync(advanceRevision: false, ct).ConfigureAwait(false);
            if (publishResult.IsFailure)
            {
                var logger = ports.Resolve<ILogger<PersonaNodeFacade>>();
                logger?.LogWarning("Profile publication after exchange link failed: {ErrorCode} - {ErrorDescription}", publishResult.Error.Code, publishResult.Error.Description);
                return DomainResult.Failure(publishResult.Error);
            }

            return DomainResult.Success();
        }).ConfigureAwait(false);
    }
    public async Task<DomainResult> UnlinkExchangeAsync(RelayEndpoint endpoint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var relayDirectory = ports.Resolve<IRelayDirectory>();
            var entries = await relayDirectory.ListAsync(ct).ConfigureAwait(false);
            var target = entries.FirstOrDefault(e => e.Endpoint == endpoint);
            if (target == null)
            {
                return DomainResult.Failure(new DomainError("NOT_FOUND", "Exchange endpoint not registered in directory."));
            }

            await relayDirectory.UnlinkIdentityAsync(target.RelayIdentityId, PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
            return DomainResult.Success();
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> ForceReDrainAsync(RelayEndpoint endpoint, CancellationToken ct = default)
    {
        await _personaHost.DrainMailboxAsync(ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async Task<DomainResult<string>> CreateInvitationAsync(RelayEndpoint endpoint, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var invitationService = ports.Resolve<IPeerInvitationService>();
            var codec = ports.Resolve<IPeerInvitationCodec>();
            var invResult = await invitationService.CreatePeerInvitationAsync(PublicIdentityId, endpoint, ct).ConfigureAwait(false);
            if (invResult.IsFailure)
            {
                return DomainResult<string>.Failure(invResult.Error);
            }

            var uriResult = codec.Encode(PeerInvitationPayload.FromDomain(invResult.Value!));
            return DomainResult<string>.Success(uriResult);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> ConnectWithInvitationAsync(string inviteUri, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(inviteUri))
        {
            return DomainResult.Failure(new DomainError("INVALID_URI", "Invite URI cannot be empty."));
        }

        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var codec = ports.Resolve<IPeerInvitationCodec>();
            var decodeResult = codec.Decode(inviteUri);
            if (decodeResult.IsFailure)
            {
                return DomainResult.Failure(decodeResult.Error);
            }

            var outboundWorkflow = ports.Resolve<IOutboundConnectionWorkflow>();
            var result = await outboundWorkflow.ConnectAsync(PublicIdentityId, decodeResult.Value, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            return result.IsSuccess ? DomainResult.Success() : DomainResult.Failure(result.Error);
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PendingInboundRequestReadModel>> GetPendingInboundRequestsAsync(CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var contacts = await ports.Resolve<IPeerContactQueryService>()
                .GetContactSummariesAsync(PublicIdentityId, ct).ConfigureAwait(false);

            var pending = contacts
                .Where(c => c.State == ContactState.PendingApproval)
                .Select(c => new PendingInboundRequestReadModel(c.IdentityId, c.DisplayName, c.AddedAtUtc))
                .ToList();

            var profileQuery = ports.Resolve<IPeerProfileQueryService>();
            if (profileQuery != null)
            {
                IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel>? profilesByRequester = null;
                try
                {
                    profilesByRequester = await profileQuery.GetProfilesAsync(PublicIdentityId, pending.Select(p => p.RequesterId), ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ports.Resolve<ILogger<PersonaNodeFacade>>()
                        ?.LogWarning(ex, "Peer profile resolution failed for pending inbound requests");
                }

                for (var i = 0; i < pending.Count; i++)
                {
                    pending[i] = pending[i] with
                    {
                        AvatarPng = await GetAvatarPngCachedAsync(ports, pending[i].RequesterId, ct).ConfigureAwait(false),
                        DisplayName = profilesByRequester != null
                            && profilesByRequester.TryGetValue(pending[i].RequesterId, out var requesterProfile)
                            && !string.IsNullOrWhiteSpace(requesterProfile.DisplayName)
                                ? requesterProfile.DisplayName
                                : pending[i].DisplayName
                    };
                }
            }

            return pending;
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> ApproveInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var workflow = ports.Resolve<IInboundConnectionWorkflow>();
            var result = await workflow.AcceptRequestAsync(PublicIdentityId, requesterId, ct).ConfigureAwait(false);
            return result.IsSuccess ? DomainResult.Success() : DomainResult.Failure(result.Error);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> RejectInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var workflow = ports.Resolve<IInboundConnectionWorkflow>();
            var result = await workflow.RejectRequestAsync(PublicIdentityId, requesterId, ct).ConfigureAwait(false);
            return result.IsSuccess ? DomainResult.Success() : DomainResult.Failure(result.Error);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> BlockInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var workflow = ports.Resolve<IInboundConnectionWorkflow>();
            var result = await workflow.BlockRequestAsync(PublicIdentityId, requesterId, ct).ConfigureAwait(false);
            return result.IsSuccess ? DomainResult.Success() : DomainResult.Failure(result.Error);
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ConversationSummaryReadModel>> GetConversationsAsync(CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var convQuery = ports.Resolve<IConversationListQueryService>();
            var nowMs = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var summaries = await convQuery.GetConversationsAsync(PublicIdentityId, nowMs, ct).ConfigureAwait(false);
            var conversations = summaries.Select(c => new ConversationSummaryReadModel(
                c.ChannelId,
                c.Title,
                IsGroup: c.Kind == ConversationChannelKind.Group,
                UnreadCount: c.UnreadCount,
                LastMessageSnippet: c.LastMessageSnippet,
                LastMessageTimeUtc: c.LastActivityTimestampUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)c.LastActivityTimestampUnixMs) : null,
                RemotePeerId: c.RemotePeerId)).ToList();

            var profileQuery = ports.Resolve<IPeerProfileQueryService>();
            for (var i = 0; i < conversations.Count; i++)
            {
                var item = conversations[i];
                if (item.RemotePeerId is { } remotePeerId)
                {
                    conversations[i] = item with
                    {
                        AvatarPng = await GetAvatarPngCachedAsync(ports, remotePeerId, ct).ConfigureAwait(false)
                    };
                }
            }

            return conversations;
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ChatMessageReadModel>> GetTranscriptAsync(ChannelId channelId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var chatQuery = ports.Resolve<IChatMessageQueryService>();
            var timeProvider = ports.Resolve<IDateTimeProvider>();
            var currentTimestampMs = (ulong)timeProvider.UtcNow.ToUnixTimeMilliseconds();
            var transcript = (await chatQuery.GetMessagesAsync(
                    channelId, before: null, limit: 500, currentTimestampMs: currentTimestampMs, ct).ConfigureAwait(false))
                .OrderBy(m => m.TimestampUnixMs)
                .ToList();

            var avatarByAuthor = new Dictionary<PublicIdentityId, byte[]?>();
            var nameByAuthor = new Dictionary<PublicIdentityId, string>();
            var profileQuery = ports.Resolve<IPeerProfileQueryService>();
            var authorIds = transcript.Select(m => m.AuthorId).Distinct().Where(id => id != PublicIdentityId).ToList();
            try
            {
                foreach (var (peerId, profile) in await profileQuery.GetProfilesAsync(PublicIdentityId, authorIds, ct).ConfigureAwait(false))
                {
                    if (!string.IsNullOrWhiteSpace(profile.DisplayName))
                    {
                        nameByAuthor[peerId] = profile.DisplayName;
                    }
                }
            }
            catch (Exception ex)
            {
                ports.Resolve<ILogger<PersonaNodeFacade>>()
                    .LogWarning(ex, "Peer profile display-name resolution failed for channel {ChannelId}", channelId);
            }

            foreach (var authorId in authorIds)
            {
                avatarByAuthor[authorId] = await GetAvatarPngCachedAsync(ports, authorId, ct).ConfigureAwait(false);
            }

            return (IReadOnlyList<ChatMessageReadModel>)transcript.Select(m => new ChatMessageReadModel(
                m.Id.Value,
                channelId,
                m.AuthorId,
                m.AuthorId == PublicIdentityId ? DisplayName : (nameByAuthor.TryGetValue(m.AuthorId, out var authorName) ? authorName : m.AuthorId.ToString()[..8]),
                m.Content,
                DateTimeOffset.FromUnixTimeMilliseconds((long)m.TimestampUnixMs),
                IsOutgoing: m.AuthorId == PublicIdentityId,
                CryptoBadgeText: "[Double Ratchet: Active]",
                Reactions: m.Reactions.ToDictionary(r => r.Emoji, r => r.Count),
                IsRead: m.ReadAtUnixMs.HasValue,
                IsEdited: m.EditedAtUnixMs.HasValue,
                SenderAvatarPng: m.AuthorId == PublicIdentityId ? IdenticonPng : avatarByAuthor.GetValueOrDefault(m.AuthorId))).ToList();
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> SendDirectMessageAsync(ChannelId channelId, string text, TimeSpan? expireAfter = null, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var channel = await FindDirectConversationAsync(ports, PublicIdentityId, channelId, ct).ConfigureAwait(false);
            if (channel == null)
            {
                return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Direct channel not found."));
            }

            var chatService = ports.Resolve<IChatService>();
            var command = new SendMessageCommand(
                channelId,
                PublicIdentityId,
                channel.RemotePeerId,
                DeviceId.Primary,
                DeliveryRoute.RelayedOneToOne,
                text);
            var result = await chatService.SendMessageAsync(command, ct).ConfigureAwait(false);
            if (result.IsFailure) return DomainResult.Failure(result.Error);

            _events.OnNext(new PersonaMessageReceivedEvent(PublicIdentityId, channelId, result.Value.Value, DateTimeOffset.UtcNow));
            return DomainResult.Success();
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> SetDisappearingTimerAsync(ChannelId channelId, uint? timerSeconds, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var chatService = ports.Resolve<IChatService>();
            return await chatService.SetDisappearingTimerAsync(channelId, timerSeconds, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> EditMessageAsync(ChannelId channelId, Guid messageId, string newText, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var channel = await FindDirectConversationAsync(ports, PublicIdentityId, channelId, ct).ConfigureAwait(false);
            if (channel == null)
            {
                return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Direct channel not found."));
            }

            var chatService = ports.Resolve<IChatService>();
            var command = new EditMessageCommand(
                new PayloadId(messageId),
                channelId,
                PublicIdentityId,
                channel.RemotePeerId,
                DeviceId.Primary,
                DeliveryRoute.RelayedOneToOne,
                newText);
            return await chatService.EditMessageAsync(command, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> MarkConversationReadAsync(ChannelId channelId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var chatQuery = ports.Resolve<IChatMessageQueryService>();
            var timeProvider = ports.Resolve<IDateTimeProvider>();
            var currentTimestampMs = (ulong)timeProvider.UtcNow.ToUnixTimeMilliseconds();
            var transcript = (await chatQuery.GetMessagesAsync(
                    channelId, before: null, limit: 500, currentTimestampMs: currentTimestampMs, ct).ConfigureAwait(false))
                .OrderBy(m => m.TimestampUnixMs)
                .ToList();
            if (transcript.Count == 0)
            {
                return DomainResult.Success();
            }

            var latest = transcript[^1];

            var conversation = await FindChannelConversationAsync(ports, PublicIdentityId, channelId, ct).ConfigureAwait(false);
            if (conversation == null)
            {
                return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Channel not found."));
            }

            var isDirect = conversation.Kind == ConversationChannelKind.Direct;
            PublicIdentityId? recipientIdentityId = isDirect ? conversation.RemotePeerId : null;
            var route = isDirect ? DeliveryRoute.RelayedOneToOne : DeliveryRoute.RelayedGroup;

            var chatService = ports.Resolve<IChatService>();
            var command = new MarkAsReadCommand(
                channelId,
                PublicIdentityId,
                latest.Id,
                recipientIdentityId,
                DeviceId.Primary,
                route);
            return await chatService.MarkAsReadAsync(command, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> AddReactionAsync(ChannelId channelId, Guid messageId, string emoji, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var channel = await FindDirectConversationAsync(ports, PublicIdentityId, channelId, ct).ConfigureAwait(false);
            if (channel == null)
            {
                return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Direct channel not found."));
            }

            var chatService = ports.Resolve<IChatService>();
            var emojiResult = Emoji.Create(emoji);
            if (emojiResult.IsFailure) return DomainResult.Failure(emojiResult.Error);
            var command = new AddReactionCommand(
                new PayloadId(messageId),
                channelId,
                PublicIdentityId,
                channel.RemotePeerId,
                DeviceId.Primary,
                DeliveryRoute.RelayedOneToOne,
                emojiResult.Value);
            return await chatService.AddReactionAsync(command, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> DeleteMessageAsync(ChannelId channelId, Guid messageId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var channel = await FindDirectConversationAsync(ports, PublicIdentityId, channelId, ct).ConfigureAwait(false);
            if (channel == null)
            {
                return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Direct channel not found."));
            }

            var chatService = ports.Resolve<IChatService>();
            var command = new DeleteMessageCommand(
                new PayloadId(messageId),
                channelId,
                PublicIdentityId,
                channel.RemotePeerId,
                DeviceId.Primary,
                DeliveryRoute.RelayedOneToOne);
            return await chatService.DeleteMessageAsync(command, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> SendAttachmentAsync(ChannelId channelId, string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath))
        {
            return DomainResult.Failure(new DomainError("FILE_NOT_FOUND", $"Attachment file {filePath} does not exist."));
        }

        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var ftFilter = ports.Resolve<FileTransferIngressFilter>();
            if (ftFilter != null)
            {
                ftFilter.IsEnabled = true;
            }

            var conversation = await FindChannelConversationAsync(ports, PublicIdentityId, channelId, ct).ConfigureAwait(false);
            IReadOnlyList<PublicIdentityId> recipients;
            if (conversation?.Kind == ConversationChannelKind.Direct)
            {
                recipients = new[] { conversation.RemotePeerId!.Value };
            }
            else
            {
                recipients = conversation?.Kind == ConversationChannelKind.Group
                    ? await GetOtherGroupMembersAsync(ports, PublicIdentityId, channelId, ct).ConfigureAwait(false)
                    : (IReadOnlyList<PublicIdentityId>)Array.Empty<PublicIdentityId>();
            }

            var ftHandler = ports.Resolve<IFileTransferActionHandler>();
            var dir = Path.GetDirectoryName(filePath) ?? ".";
            var fileName = Path.GetFileName(filePath);
            var sourceRoot = RootDirectoryPath.Parse(dir);
            var relativePath = SanitizedRelativePath.Parse(fileName);

            var result = await ftHandler.InitiateTransferAsync(
                channelId,
                PublicIdentityId,
                recipients,
                sourceRoot,
                new[] { relativePath },
                DirectWanPolicy.DisabledByDefault,
                ct: ct).ConfigureAwait(false);

            return result.IsSuccess ? DomainResult.Success() : DomainResult.Failure(result.Error);
        }).ConfigureAwait(false);
    }

    public Task SetFileTransferIngressEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _personaHost.AllowFileTransfers = enabled;
        return Task.CompletedTask;
    }

    public async Task SetDownloadRateLimitAsync(long? maxBytesPerSecond, CancellationToken ct = default)
    {
        await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var rateLimiter = ports.Resolve<ITransferRateLimiter>();
            var downloadCap = maxBytesPerSecond.HasValue
                ? BandwidthLimit.Capped(TransferBandwidth.FromBytesPerSecond(maxBytesPerSecond.Value))
                : BandwidthLimit.Unlimited;

            await rateLimiter.SetGlobalSpeedCapsAsync(downloadCap, BandwidthLimit.Unlimited, ct).ConfigureAwait(false);
            return 0;
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult<TransferSessionId>> InitiateFileTransferAsync(
        ChannelId channelId,
        RootDirectoryPath sourceRoot,
        IReadOnlyList<SanitizedRelativePath> relativePaths,
        RootBundleName? customBundleName = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sourceRoot);
        ArgumentNullException.ThrowIfNull(relativePaths);

        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var conversation = await FindChannelConversationAsync(ports, PublicIdentityId, channelId, ct).ConfigureAwait(false);

            IReadOnlyList<PublicIdentityId> recipients;
            bool isGroupTransfer;
            if (conversation?.Kind == ConversationChannelKind.Direct)
            {
                recipients = new[] { conversation.RemotePeerId!.Value };
                isGroupTransfer = false;
            }
            else if (conversation?.Kind == ConversationChannelKind.Group)
            {
                recipients = await GetOtherGroupMembersAsync(ports, PublicIdentityId, channelId, ct).ConfigureAwait(false);
                isGroupTransfer = true;
            }
            else
            {
                return DomainResult<TransferSessionId>.Failure(new DomainError("CHANNEL_NOT_FOUND", "Transfer channel was not found in the persona's own channel repository."));
            }

            var ftHandler = ports.Resolve<IFileTransferActionHandler>();
            return await ftHandler.InitiateTransferAsync(
                channelId,
                PublicIdentityId,
                recipients,
                sourceRoot,
                relativePaths,
                DirectWanPolicy.DisabledByDefault,
                customBundleName,
                isGroupTransfer: isGroupTransfer,
                ct: ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> AcceptFileTransferAsync(TransferSessionId sessionId, RootDirectoryPath destinationFolder, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var ftHandler = ports.Resolve<IFileTransferActionHandler>();
            return await ftHandler.AcceptTransferAsync(sessionId, destinationFolder, ct: ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> PauseFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var ftHandler = ports.Resolve<IFileTransferActionHandler>();
            return await ftHandler.PauseTransferAsync(sessionId, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> ResumeFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var ftHandler = ports.Resolve<IFileTransferActionHandler>();
            return await ftHandler.ResumeTransferAsync(sessionId, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> CancelFileTransferAsync(TransferSessionId sessionId, TransferTerminationReason reason, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var ftHandler = ports.Resolve<IFileTransferActionHandler>();
            return await ftHandler.CancelTransferAsync(sessionId, reason, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> StopSeedingFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var ftHandler = ports.Resolve<IFileTransferActionHandler>();
            return await ftHandler.StopSeedingAsync(sessionId, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TransferSessionReadModel>> GetFileTransfersAsync(CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var queryService = ports.Resolve<IFileTransferQueryService>();
            return await queryService.GetAllTransfersAsync(ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult<ChannelId>> CreateGroupAsync(string title, RelayEndpoint relay, IReadOnlyList<PublicIdentityId> members, string? description = null, byte[]? avatarImageBytes = null, string? avatarMimeType = null, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var lifecycle = ports.Resolve<IGroupLifecycleService>();

            var avatar = avatarImageBytes is not null
                ? new GroupAvatarUpload(new MemoryStream(avatarImageBytes, writable: false), avatarMimeType ?? "application/octet-stream")
                : (GroupAvatarUpload?)null;
            var result = await lifecycle.CreateGroupAsync(
                new CreateGroupCommand(PublicIdentityId, title, relay, members, description, avatar), ct).ConfigureAwait(false);

            if (result.IsSuccess)
            {
                var timeProvider = ports.Resolve<IDateTimeProvider>();
                _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, result.Value!, timeProvider.UtcNow));
            }

            return result;
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PendingGroupInviteReadModel>> GetPendingGroupInvitesAsync(CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var inviteQuery = ports.Resolve<IGroupInvitationQueryService>();
            var contactQuery = ports.Resolve<IPeerContactQueryService>();

            var pending = await inviteQuery.GetPendingInvitationsAsync(PublicIdentityId, ct).ConfigureAwait(false);
            var result = new List<PendingGroupInviteReadModel>();

            foreach (var inv in pending)
            {
                if (inv.InviterId == PublicIdentityId)
                {
                    continue;
                }

                var contact = await contactQuery.GetContactDetailAsync(PublicIdentityId, inv.InviterId, ct).ConfigureAwait(false);
                var inviterName = contact?.DisplayName ?? ("#" + inv.InviterId.ToString()[..8]);
                var expiresAt = DateTimeOffset.FromUnixTimeMilliseconds((long)inv.ExpiresAtUnixMs);

                result.Add(new PendingGroupInviteReadModel(
                    inv.InvitationId.Value,
                    inv.TargetGroupChannelId,
                    inv.GroupName,
                    inv.InviterId,
                    inviterName,
                    expiresAt));
            }

            return result;
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> AcceptGroupInviteAsync(string invitationId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var inviteQuery = ports.Resolve<IGroupInvitationQueryService>();
            var lifecycle = ports.Resolve<IGroupLifecycleService>();

            var invId = new InvitationId(invitationId);
            var invitation = (await inviteQuery.GetPendingInvitationsAsync(PublicIdentityId, ct).ConfigureAwait(false))
                .FirstOrDefault(i => i.InvitationId == invId);
            if (invitation == null)
            {
                return DomainResult.Failure(new DomainError("INVITATION_NOT_FOUND", "Group invitation was not found."));
            }

            var result = await lifecycle.AcceptGroupInvitationAsync(
                new AcceptGroupInvitationCommand(invId, PublicIdentityId), ct).ConfigureAwait(false);

            if (result.IsSuccess)
            {
                _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, invitation.TargetGroupChannelId, DateTimeOffset.UtcNow));
            }

            return result;
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> DeclineGroupInviteAsync(string invitationId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var inviteQuery = ports.Resolve<IGroupInvitationQueryService>();
            var lifecycle = ports.Resolve<IGroupLifecycleService>();

            var invId = new InvitationId(invitationId);
            var invitation = (await inviteQuery.GetPendingInvitationsAsync(PublicIdentityId, ct).ConfigureAwait(false))
                .FirstOrDefault(i => i.InvitationId == invId);
            if (invitation == null)
            {
                return DomainResult.Failure(new DomainError("INVITATION_NOT_FOUND", "Group invitation was not found."));
            }

            return await lifecycle.DeclineGroupInvitationAsync(
                new DeclineGroupInvitationCommand(invId, PublicIdentityId), ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> AcceptGroupInviteAsync(ChannelId channelId, string groupName, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var inviteQuery = ports.Resolve<IGroupInvitationQueryService>();

            var pendingInvites = await inviteQuery.GetPendingInvitationsAsync(PublicIdentityId, ct).ConfigureAwait(false);
            var invite = pendingInvites.FirstOrDefault(i => i.TargetGroupChannelId == channelId);
            if (invite == null)
            {
                return DomainResult.Failure(new DomainError("INVITATION_NOT_FOUND", $"No pending group invitation found for group '{groupName}'."));
            }

            return await AcceptGroupInviteAsync(invite.InvitationId.Value, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> SendGroupMessageAsync(ChannelId channelId, string text, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var chatService = ports.Resolve<IChatService>();
            var command = new SendMessageCommand(
                channelId,
                PublicIdentityId,
                null,
                DeviceId.Primary,
                DeliveryRoute.RelayedGroup,
                text);
            var result = await chatService.SendMessageAsync(command, ct).ConfigureAwait(false);
            if (result.IsFailure) return DomainResult.Failure(result.Error);

            _events.OnNext(new PersonaMessageReceivedEvent(PublicIdentityId, channelId, result.Value.Value, DateTimeOffset.UtcNow));
            return DomainResult.Success();
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> EvictGroupMemberAsync(ChannelId channelId, PublicIdentityId memberToEvict, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var lifecycle = ports.Resolve<IGroupLifecycleService>();

            var result = await lifecycle.EvictGroupMemberAsync(
                new EvictGroupMemberCommand(channelId, PublicIdentityId, memberToEvict), ct).ConfigureAwait(false);

            if (result.IsSuccess)
            {
                _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
            }

            return result;
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> ChangeGroupMemberRoleAsync(ChannelId channelId, PublicIdentityId targetMemberId, Percolator.Domain.Channels.ValueObjects.ChannelRole newRole, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var lifecycle = ports.Resolve<IGroupLifecycleService>();
            var result = await lifecycle.ChangeMemberRoleAsync(
                new ChangeGroupMemberRoleCommand(channelId, PublicIdentityId, targetMemberId, newRole), ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
            }
            return result;
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult<Percolator.Apps.Chat.Features.GroupInvitations.InvitationId>> InviteGroupMemberAsync(ChannelId channelId, PublicIdentityId inviteeId, Percolator.Domain.Channels.ValueObjects.ChannelRole role = Percolator.Domain.Channels.ValueObjects.ChannelRole.Member, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var lifecycle = ports.Resolve<IGroupLifecycleService>();
            var result = await lifecycle.InviteGroupMemberAsync(
                new InviteGroupMemberCommand(channelId, PublicIdentityId, inviteeId, role), ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
            }
            return result;
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> UpdateOwnGroupProfileAsync(ChannelId channelId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var lifecycle = ports.Resolve<IGroupLifecycleService>();
            var result = await lifecycle.UpdateOwnMemberProfileAsync(
                new UpdateOwnGroupProfileCommand(channelId, PublicIdentityId), ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
            }
            return result;
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> SetGroupAvatarAsync(ChannelId channelId, byte[]? imageBytes, string? mimeType = null, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var lifecycle = ports.Resolve<IGroupLifecycleService>();
            var avatar = imageBytes is not null
                ? new GroupAvatarUpload(new MemoryStream(imageBytes, writable: false), mimeType ?? "application/octet-stream")
                : (GroupAvatarUpload?)null;
            var result = await lifecycle.SetGroupAvatarAsync(
                new SetGroupAvatarCommand(channelId, PublicIdentityId, avatar), ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
            }
            return result;
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> SetGroupDescriptionAsync(ChannelId channelId, string? description, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var lifecycle = ports.Resolve<IGroupLifecycleService>();
            var result = await lifecycle.SetGroupDescriptionAsync(
                new SetGroupDescriptionCommand(channelId, PublicIdentityId, description), ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
            }
            return result;
        }).ConfigureAwait(false);
    }

    public async Task<Percolator.Apps.Chat.Features.Groups.GroupProfileReadModel?> GetGroupProfileAsync(ChannelId channelId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            return await ports.Resolve<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>()
                .GetGroupProfileAsync(channelId, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> RenameGroupAsync(ChannelId channelId, string newTitle, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var lifecycle = ports.Resolve<IGroupLifecycleService>();

            var result = await lifecycle.RenameGroupAsync(
                new RenameGroupCommand(channelId, PublicIdentityId, newTitle), ct).ConfigureAwait(false);

            if (result.IsSuccess)
            {
                _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
            }

            return result;
        }).ConfigureAwait(false);
    }

    public async Task<ulong?> GetGroupEpochAsync(ChannelId channelId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            // Epoch is only meaningful for members who can still decrypt: active members.
            var members = await ports.Resolve<IGroupMemberQueryService>()
                .GetGroupMembersAsync(channelId, ct).ConfigureAwait(false);
            var self = members.FirstOrDefault(m => m.MemberId == PublicIdentityId);
            if (self == null || self.State is not MembershipState.Active)
            {
                return null;
            }

            return await ports.Resolve<IGroupEpochQueryService>()
                .GetCurrentEpochAsync(channelId, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GroupMemberReadModel>> GetGroupMembersAsync(ChannelId channelId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var memberQuery = ports.Resolve<IGroupMemberQueryService>();
            return await memberQuery.GetGroupMembersAsync(channelId, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> IntroducePeerAsync(ChannelId channelId, PublicIdentityId candidatePeerId, string? note = null, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var chatService = ports.Resolve<IChatService>();

            var contact = await ports.Resolve<IPeerContactQueryService>()
                .GetContactDetailAsync(PublicIdentityId, candidatePeerId, ct).ConfigureAwait(false);
            var candidateDisplayName = contact?.DisplayName ?? candidatePeerId.ToString()[..8];
            var forwardChannelId = await FindDirectChannelIdForPeerAsync(ports, PublicIdentityId, candidatePeerId, ct).ConfigureAwait(false);

            var command = new RequestIntroductionConsentCommand(
                channelId,
                PublicIdentityId,
                candidatePeerId,
                candidateDisplayName,
                forwardChannelId,
                note);
            var result = await chatService.RequestIntroductionConsentAsync(command, ct).ConfigureAwait(false);
            return result.IsSuccess ? DomainResult.Success() : DomainResult.Failure(result.Error);
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<IntroductionConsentReadModel>> GetPendingIntroductionConsentsAsync(CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var pending = await ports.Resolve<IPeerIntroductionConsentQueryService>()
                .GetPendingInboundRequestsAsync(PublicIdentityId, ct).ConfigureAwait(false);
            return (IReadOnlyList<IntroductionConsentReadModel>)pending
                .Select(c => new IntroductionConsentReadModel(
                    c.RequestId,
                    c.ChannelId,
                    c.RemotePeerId,
                    c.CandidatePeerId,
                    c.CandidateDisplayName,
                    c.Note,
                    c.CreatedAtUtc))
                .ToList();
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> RespondToIntroductionConsentAsync(IntroductionConsentId consentId, IntroductionConsentDecision decision, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var chatService = ports.Resolve<IChatService>();
            var command = new RespondToIntroductionConsentCommand(consentId, decision == IntroductionConsentDecision.Allow);
            return await chatService.RespondToIntroductionConsentAsync(command, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> RerollProfileAsync(string? newDisplayName = null, CancellationToken ct = default)
    {
        var targetName = newDisplayName ?? DisplayName;
        var newIdenticon = IdenticonGenerator.CreatePng((uint)targetName.Trim().GetHashCode());
        var res = await _personaHost.RerollIdentityProfileAsync(targetName, newIdenticon, ct).ConfigureAwait(false);
        _events.OnNext(new PersonaProfileUpdatedEvent(PublicIdentityId, targetName, newIdenticon, DateTimeOffset.UtcNow));
        return res;
    }

    public async Task<string?> GetPeerProfileDisplayNameAsync(PublicIdentityId peerId, CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var profileQuery = ports.Resolve<IPeerProfileQueryService>();
            var profile = await profileQuery.GetProfileAsync(PublicIdentityId, peerId, ct).ConfigureAwait(false);
            return profile?.DisplayName;
        }).ConfigureAwait(false);
    }

    private async Task<byte[]?> GetAvatarPngCachedAsync(
        ISimulatorScopedPorts ports, PublicIdentityId peerId, CancellationToken ct)
    {
        try
        {
            var profileQuery = ports.Resolve<IPeerProfileQueryService>();
            var profile = await profileQuery.GetProfileAsync(PublicIdentityId, peerId, ct).ConfigureAwait(false);
            if (profile is null)
            {
                return null;
            }

            if (_avatarCache.TryGet(peerId, profile.Revision, out var cached))
            {
                return cached;
            }

            var avatar = await ports.Resolve<IPeerAvatarQueryService>()
                .GetAvatarAsync(PublicIdentityId, peerId, ct).ConfigureAwait(false);
            if (avatar is not null)
            {
                // No negative caching: a null result can mean "no avatar", "blob not yet
                // downloaded", or "snapshot not yet persisted" — none are safe to pin for a
                // whole revision. The next read retries the cache gate.
                _avatarCache.Set(peerId, profile.Revision, avatar.ToArray());
            }

            return avatar?.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Avatar decoration is best-effort: a query failure must not fail the enclosing
            // roster/request/transcript read.
            ports.Resolve<ILogger<PersonaNodeFacade>>()
                .LogWarning(ex, "Failed to resolve avatar for peer {PeerId}; rendering without avatar.", peerId);
            return null;
        }
    }

    public async Task<PersonaCryptoStateReadModel> GetCryptoStateAsync(CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var maintenance = ports.Resolve<IPreKeyMaintenanceService>();
            var stateResult = await maintenance.GetLocalPreKeyStateAsync(PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
            var state = stateResult.Value!;

            return new PersonaCryptoStateReadModel(
                Convert.ToHexString(state.IdentityPublicKey.Span),
                state.CurrentSignedPreKeyPublic is { } spk ? Convert.ToHexString(spk.Span) : string.Empty,
                state.CurrentSignedPreKeyId,
                state.AvailableOneTimePreKeyCount,
                1,
                state.AvailablePqOneTimePreKeyCount,
                state.CurrentPqSignedPreKeyId);
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> RotateSignedPreKeyAsync(CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var maintenance = ports.Resolve<IPreKeyMaintenanceService>();
            var result = await maintenance.ForceRotateSignedPreKeyAsync(PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
            _events.OnNext(new PersonaCryptoStateChangedEvent(PublicIdentityId, DateTimeOffset.UtcNow));
            return result;
        }).ConfigureAwait(false);
    }

    public async Task<DomainResult> ReplenishOneTimePreKeysAsync(CancellationToken ct = default)
    {
        return await _personaHost.ExecuteScopedAsync(async ports =>
        {
            var maintenance = ports.Resolve<IPreKeyMaintenanceService>();
            var result = await maintenance.ReplenishOneTimePreKeysAsync(PublicIdentityId, DeviceId.Primary, 25u, ct).ConfigureAwait(false);
            _events.OnNext(new PersonaCryptoStateChangedEvent(PublicIdentityId, DateTimeOffset.UtcNow));
            return result;
        }).ConfigureAwait(false);
    }

    private static async Task<Percolator.Apps.Chat.Features.Messaging.ConversationSummaryReadModel?> FindChannelConversationAsync(
        ISimulatorScopedPorts ports, PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct)
    {
        var convQuery = ports.Resolve<IConversationListQueryService>();
        var timeProvider = ports.Resolve<IDateTimeProvider>();
        var convs = await convQuery.GetConversationsAsync(
            ownerId, (ulong)timeProvider.UtcNow.ToUnixTimeMilliseconds(), ct).ConfigureAwait(false);
        return convs.FirstOrDefault(c => c.ChannelId == channelId);
    }

    private static async Task<Percolator.Apps.Chat.Features.Messaging.ConversationSummaryReadModel?> FindDirectConversationAsync(
        ISimulatorScopedPorts ports, PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct)
    {
        var conversation = await FindChannelConversationAsync(ports, ownerId, channelId, ct).ConfigureAwait(false);
        return conversation?.Kind == ConversationChannelKind.Direct ? conversation : null;
    }

    private static async Task<ChannelId?> FindDirectChannelIdForPeerAsync(
        ISimulatorScopedPorts ports, PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct)
    {
        var convQuery = ports.Resolve<IConversationListQueryService>();
        var timeProvider = ports.Resolve<IDateTimeProvider>();
        var convs = await convQuery.GetConversationsAsync(
            ownerId, (ulong)timeProvider.UtcNow.ToUnixTimeMilliseconds(), ct).ConfigureAwait(false);
        return convs.FirstOrDefault(c => c.Kind == ConversationChannelKind.Direct && c.RemotePeerId == peerId)?.ChannelId;
    }

    private static async Task<IReadOnlyList<PublicIdentityId>> GetOtherGroupMembersAsync(
        ISimulatorScopedPorts ports, PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct)
    {
        var members = await ports.Resolve<IGroupMemberQueryService>()
            .GetGroupMembersAsync(channelId, ct).ConfigureAwait(false);
        return members.Where(m => m.MemberId != ownerId).Select(m => m.MemberId).ToList();
    }

}
