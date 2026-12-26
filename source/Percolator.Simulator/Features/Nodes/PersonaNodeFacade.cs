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
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;
using Percolator.Simulator.Features.DirectChat;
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

        var eventSubscriber = _personaHost.Services.GetService<IEventSubscriber>();
        if (eventSubscriber != null)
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
        }
    }

    public async Task SetDrainActiveAsync(bool active)
    {
        await _personaHost.SetListeningAsync(active).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LinkedExchangeReadModel>> GetLinkedExchangesAsync(CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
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
    }

    public Task<DomainResult> LinkExchangeAsync(RelayEndpoint endpoint, CancellationToken ct = default)
        => LinkExchangeAsync(endpoint, relaySigningPublicKey: null, ct);

    public async Task<DomainResult> LinkExchangeAsync(RelayEndpoint endpoint, IdentityKey? relaySigningPublicKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        using var scope = _personaHost.Services.CreateScope();
        var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
        if (relaySigningPublicKey is null)
        {
            // Resolve the pinned key from an existing registration; a never-registered
            // relay must supply its signing key out-of-band (fail-closed).
            var entries = await relayDirectory.ListAsync(ct).ConfigureAwait(false);
            relaySigningPublicKey = entries.FirstOrDefault(e => e.Endpoint == endpoint)?.RelaySigningPublicKey;
            if (relaySigningPublicKey is null)
            {
                return DomainResult.Failure(new DomainError(
                    "RELAY_SIGNING_KEY_MISSING", "Relay has no pinned signing key to derive its canonical identity."));
            }
        }

        var relayIdentityId = RelayRegistration.DeriveRelayIdentityId(relaySigningPublicKey);
        var regResult = await relayDirectory.RegisterRemoteRelayAsync(endpoint, relaySigningPublicKey, ct: ct).ConfigureAwait(false);
        if (regResult.IsFailure && regResult.Error.Code != "RELAY_ALREADY_REGISTERED")
        {
            return DomainResult.Failure(regResult.Error);
        }

        var linkResult = await relayDirectory.LinkIdentityAsync(
            relayIdentityId, PublicIdentityId, DeviceId.Primary, _personaHost.MailboxDrainToken, ct).ConfigureAwait(false);
        if (linkResult.IsFailure)
        {
            return DomainResult.Failure(linkResult.Error);
        }

        var provResult = await relayDirectory.EnsureMailboxProvisionedAsync(relayIdentityId, PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
        if (provResult.IsFailure)
        {
            return DomainResult.Failure(provResult.Error);
        }

        var provisioner = scope.ServiceProvider.GetRequiredService<IRelayMailboxProvisioner>();
        var tokensResult = await relayDirectory.GetMailboxTokensAsync(PublicIdentityId, DeviceId.Primary, relayIdentityId, ct).ConfigureAwait(false);
        if (tokensResult.IsSuccess)
        {
            await provisioner.PublishPreKeyBundleAsync(PublicIdentityId, DeviceId.Primary, endpoint, tokensResult.Value!, 0u, 0u, ct).ConfigureAwait(false);
        }

        var publishResult = await _personaHost.PublishProfileAsync(advanceRevision: false, ct).ConfigureAwait(false);
        if (publishResult.IsFailure)
        {
            var logger = scope.ServiceProvider.GetService<ILogger<PersonaNodeFacade>>();
            logger?.LogWarning("Profile publication after exchange link failed: {ErrorCode} - {ErrorDescription}", publishResult.Error.Code, publishResult.Error.Description);
            return DomainResult.Failure(publishResult.Error);
        }

        return DomainResult.Success();
    }

    public async Task<DomainResult> UnlinkExchangeAsync(RelayEndpoint endpoint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        using var scope = _personaHost.Services.CreateScope();
        var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
        var entries = await relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var target = entries.FirstOrDefault(e => e.Endpoint == endpoint);
        if (target == null)
        {
            return DomainResult.Failure(new DomainError("NOT_FOUND", "Exchange endpoint not registered in directory."));
        }

        await relayDirectory.UnlinkIdentityAsync(target.RelayIdentityId, PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async Task<DomainResult> ForceReDrainAsync(RelayEndpoint endpoint, CancellationToken ct = default)
    {
        await _personaHost.DrainMailboxAsync(ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async Task<DomainResult<string>> CreateInvitationAsync(RelayEndpoint endpoint, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var codec = scope.ServiceProvider.GetRequiredService<IPeerInvitationCodec>();
        var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
        var entries = await relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var relaySigningKey = entries.FirstOrDefault(e => e.Endpoint == endpoint)?.RelaySigningPublicKey;
        if (relaySigningKey is null)
        {
            return DomainResult<string>.Failure(new DomainError(
                "RELAY_SIGNING_KEY_MISSING", "Relay has no pinned signing key."));
        }

        var payload = new PeerInvitationPayload(
            PublicIdentityId,
            _personaHost.IdentityPublicKey,
            endpoint,
            relaySigningKey);

        var uriResult = codec.Encode(payload);
        return await Task.FromResult(DomainResult<string>.Success(uriResult));
    }

    public async Task<DomainResult> ConnectWithInvitationAsync(string inviteUri, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(inviteUri))
        {
            return DomainResult.Failure(new DomainError("INVALID_URI", "Invite URI cannot be empty."));
        }

        using var scope = _personaHost.Services.CreateScope();
        var codec = scope.ServiceProvider.GetRequiredService<IPeerInvitationCodec>();
        var decodeResult = codec.Decode(inviteUri);
        if (decodeResult.IsFailure)
        {
            return DomainResult.Failure(decodeResult.Error);
        }

        var outboundWorkflow = scope.ServiceProvider.GetRequiredService<IOutboundConnectionWorkflow>();
        var result = await outboundWorkflow.ConnectAsync(PublicIdentityId, decodeResult.Value, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        return result.IsSuccess ? DomainResult.Success() : DomainResult.Failure(result.Error);
    }

    public async Task<IReadOnlyList<PendingInboundRequestReadModel>> GetPendingInboundRequestsAsync(CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var contactRepo = scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();
        var contacts = await contactRepo.GetAllForOwnerAsync(PublicIdentityId, ct).ConfigureAwait(false);

        var pending = contacts
            .Where(c => c.State == ContactState.PendingApproval)
            .Select(c => new PendingInboundRequestReadModel(c.RemotePeerId, c.Nickname.Value, c.CreatedAtUtc))
            .ToList();

        var profileQuery = scope.ServiceProvider.GetService<IPeerProfileQueryService>();
        if (profileQuery != null)
        {
            IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel>? profilesByRequester = null;
            try
            {
                profilesByRequester = await profileQuery.GetProfilesAsync(PublicIdentityId, pending.Select(p => p.RequesterId), ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                scope.ServiceProvider.GetService<ILogger<PersonaNodeFacade>>()
                    ?.LogWarning(ex, "Peer profile resolution failed for pending inbound requests");
            }

            for (var i = 0; i < pending.Count; i++)
            {
                pending[i] = pending[i] with
                {
                    AvatarPng = await GetAvatarPngCachedAsync(profileQuery, pending[i].RequesterId, ct).ConfigureAwait(false),
                    DisplayName = profilesByRequester != null
                        && profilesByRequester.TryGetValue(pending[i].RequesterId, out var requesterProfile)
                        && !string.IsNullOrWhiteSpace(requesterProfile.DisplayName)
                            ? requesterProfile.DisplayName
                            : pending[i].DisplayName
                };
            }
        }

        return pending;
    }

    public async Task<DomainResult> ApproveInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IInboundConnectionWorkflow>();
        var result = await workflow.AcceptRequestAsync(PublicIdentityId, requesterId, ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return DomainResult.Failure(result.Error);
        }

        // Relay protocol flow: Send inviter's Profile Capability to requester
        // so the requester acquires the inviter's authentic DeliveryToken on this Exchange.
        // Best-effort: the contact is already approved, so a share failure must not fail the approval.
        try
        {
            var routingRepo = scope.ServiceProvider.GetRequiredService<IPeerMailboxRoutingRepository>();
            var route = await routingRepo.GetByPeerIdAsync(PublicIdentityId, requesterId, ct).ConfigureAwait(false);
            var profileSync = scope.ServiceProvider.GetRequiredService<IProfileSyncWorkflow>();
            var shareRes = await profileSync.ShareProfileWithPeerAsync(
                PublicIdentityId, requesterId, _personaHost.ProfileRevision,
                relayEndpoint: route?.RelayEndpoint, ct: ct).ConfigureAwait(false);
            if (!shareRes.IsSuccess)
            {
                var logger = scope.ServiceProvider.GetService<ILogger<PersonaNodeFacade>>();
                logger?.LogWarning("Failed to dispatch ProfileCapability reply: {ErrorCode} - {ErrorDescription}", shareRes.Error.Code, shareRes.Error.Description);
            }
        }
        catch (Exception ex)
        {
            var logger = scope.ServiceProvider.GetService<ILogger<PersonaNodeFacade>>();
            logger?.LogWarning(ex, "Failed to dispatch ProfileCapability reply: {Message}", ex.Message);
        }

        return DomainResult.Success();
    }

    public async Task<DomainResult> RejectInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IInboundConnectionWorkflow>();
        var result = await workflow.RejectRequestAsync(PublicIdentityId, requesterId, ct).ConfigureAwait(false);
        return result.IsSuccess ? DomainResult.Success() : DomainResult.Failure(result.Error);
    }

    public async Task<DomainResult> BlockInboundRequestAsync(PublicIdentityId requesterId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IInboundConnectionWorkflow>();
        var result = await workflow.BlockRequestAsync(PublicIdentityId, requesterId, ct).ConfigureAwait(false);
        return result.IsSuccess ? DomainResult.Success() : DomainResult.Failure(result.Error);
    }

    public async Task<IReadOnlyList<ConversationSummaryReadModel>> GetConversationsAsync(CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var convQuery = scope.ServiceProvider.GetService<IConversationListQueryService>();
        if (convQuery != null)
        {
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

            var profileQuery = scope.ServiceProvider.GetService<IPeerProfileQueryService>();
            if (profileQuery != null)
            {
                for (var i = 0; i < conversations.Count; i++)
                {
                    var item = conversations[i];
                    if (item.RemotePeerId is { } remotePeerId)
                    {
                        conversations[i] = item with
                        {
                            AvatarPng = await GetAvatarPngCachedAsync(profileQuery, remotePeerId, ct).ConfigureAwait(false)
                        };
                    }
                }
            }

            return conversations;
        }

        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var groups = await channelRepo.GetAllGroupsForOwnerAsync(PublicIdentityId, ct).ConfigureAwait(false);

        var list = new List<ConversationSummaryReadModel>();
        foreach (var ch in groups)
        {
            list.Add(new ConversationSummaryReadModel(
                ch.Id,
                ch.Name,
                IsGroup: true,
                UnreadCount: 0,
                LastMessageSnippet: null,
                LastMessageTimeUtc: null));
        }

        return list;
    }

    public async Task<IReadOnlyList<ChatMessageReadModel>> GetTranscriptAsync(ChannelId channelId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var chatQuery = scope.ServiceProvider.GetRequiredService<ISimulatorChatQueryService>();
        var transcript = await chatQuery.GetTranscriptAsync(channelId, ct).ConfigureAwait(false);

        var avatarByAuthor = new Dictionary<PublicIdentityId, byte[]?>();
        var nameByAuthor = new Dictionary<PublicIdentityId, string>();
        var profileQuery = scope.ServiceProvider.GetService<IPeerProfileQueryService>();
        if (profileQuery != null)
        {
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
                scope.ServiceProvider.GetService<ILogger<PersonaNodeFacade>>()
                    ?.LogWarning(ex, "Peer profile display-name resolution failed for channel {ChannelId}", channelId);
            }

            foreach (var authorId in authorIds)
            {
                avatarByAuthor[authorId] = await GetAvatarPngCachedAsync(profileQuery, authorId, ct).ConfigureAwait(false);
            }
        }

        return transcript.Select(m => new ChatMessageReadModel(
            m.MessageId,
            channelId,
            m.AuthorId,
            m.AuthorId == PublicIdentityId ? DisplayName : (nameByAuthor.TryGetValue(m.AuthorId, out var authorName) ? authorName : m.AuthorId.ToString()[..8]),
            m.Content,
            DateTimeOffset.FromUnixTimeMilliseconds((long)m.TimestampUnixMs),
            IsOutgoing: m.AuthorId == PublicIdentityId,
            CryptoBadgeText: "[Double Ratchet: Active]",
            Reactions: m.Reactions.GroupBy(r => r).ToDictionary(g => g.Key, g => g.Count()),
            IsRead: m.ReadAtUnixMs.HasValue,
            IsEdited: m.EditedAtUnixMs.HasValue,
            SenderAvatarPng: m.AuthorId == PublicIdentityId ? IdenticonPng : avatarByAuthor.GetValueOrDefault(m.AuthorId))).ToList();
    }

    public async Task<DomainResult> SendDirectMessageAsync(ChannelId channelId, string text, TimeSpan? expireAfter = null, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var channel = await channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
        if (channel == null)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Direct channel not found."));
        }

        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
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
    }

    public async Task<DomainResult> SetDisappearingTimerAsync(ChannelId channelId, uint? timerSeconds, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        return await chatService.SetDisappearingTimerAsync(channelId, timerSeconds, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> EditMessageAsync(ChannelId channelId, Guid messageId, string newText, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var channel = await channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
        if (channel == null)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Direct channel not found."));
        }

        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        var command = new EditMessageCommand(
            new PayloadId(messageId),
            channelId,
            PublicIdentityId,
            channel.RemotePeerId,
            DeviceId.Primary,
            DeliveryRoute.RelayedOneToOne,
            newText);
        return await chatService.EditMessageAsync(command, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> MarkConversationReadAsync(ChannelId channelId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var chatQuery = scope.ServiceProvider.GetRequiredService<ISimulatorChatQueryService>();
        var transcript = await chatQuery.GetTranscriptAsync(channelId, ct).ConfigureAwait(false);
        if (transcript.Count == 0)
        {
            return DomainResult.Success();
        }

        var latest = transcript[^1];

        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var directChannel = await channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);

        PublicIdentityId? recipientIdentityId;
        DeliveryRoute route;
        if (directChannel != null)
        {
            recipientIdentityId = directChannel.RemotePeerId;
            route = DeliveryRoute.RelayedOneToOne;
        }
        else
        {
            var group = await channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
            if (group == null)
            {
                return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Channel not found."));
            }

            recipientIdentityId = null;
            route = DeliveryRoute.RelayedGroup;
        }

        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        var command = new MarkAsReadCommand(
            channelId,
            PublicIdentityId,
            new PayloadId(latest.MessageId),
            recipientIdentityId,
            DeviceId.Primary,
            route);
        return await chatService.MarkAsReadAsync(command, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> AddReactionAsync(ChannelId channelId, Guid messageId, string emoji, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var channel = await channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
        if (channel == null)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Direct channel not found."));
        }

        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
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
    }

    public async Task<DomainResult> DeleteMessageAsync(ChannelId channelId, Guid messageId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var channel = await channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
        if (channel == null)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Direct channel not found."));
        }

        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        var command = new DeleteMessageCommand(
            new PayloadId(messageId),
            channelId,
            PublicIdentityId,
            channel.RemotePeerId,
            DeviceId.Primary,
            DeliveryRoute.RelayedOneToOne);
        return await chatService.DeleteMessageAsync(command, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> SendAttachmentAsync(ChannelId channelId, string filePath, CancellationToken ct = default)
    {
        if (!File.Exists(filePath))
        {
            return DomainResult.Failure(new DomainError("FILE_NOT_FOUND", $"Attachment file {filePath} does not exist."));
        }

        using var scope = _personaHost.Services.CreateScope();
        var ftFilter = scope.ServiceProvider.GetService<FileTransferIngressFilter>();
        if (ftFilter != null)
        {
            ftFilter.IsEnabled = true;
        }

        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var directChannel = await channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
        IReadOnlyList<PublicIdentityId> recipients;
        if (directChannel != null)
        {
            recipients = new[] { directChannel.RemotePeerId };
        }
        else
        {
            var grp = await channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
            recipients = grp?.Members.Where(m => m.Id != PublicIdentityId).Select(m => m.Id).ToList() ?? (IReadOnlyList<PublicIdentityId>)Array.Empty<PublicIdentityId>();
        }

        var ftHandler = scope.ServiceProvider.GetRequiredService<IFileTransferActionHandler>();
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
    }

    public Task SetFileTransferIngressEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _personaHost.AllowFileTransfers = enabled;
        return Task.CompletedTask;
    }

    public async Task SetDownloadRateLimitAsync(long? maxBytesPerSecond, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var rateLimiter = scope.ServiceProvider.GetRequiredService<ITransferRateLimiter>();
        var downloadCap = maxBytesPerSecond.HasValue
            ? BandwidthLimit.Capped(TransferBandwidth.FromBytesPerSecond(maxBytesPerSecond.Value))
            : BandwidthLimit.Unlimited;

        await rateLimiter.SetGlobalSpeedCapsAsync(downloadCap, BandwidthLimit.Unlimited, ct).ConfigureAwait(false);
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

        using var scope = _personaHost.Services.CreateScope();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var directChannel = await channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);

        IReadOnlyList<PublicIdentityId> recipients;
        bool isGroupTransfer;
        if (directChannel != null)
        {
            recipients = new[] { directChannel.RemotePeerId };
            isGroupTransfer = false;
        }
        else
        {
            var groupChannel = await channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
            if (groupChannel == null)
            {
                return DomainResult<TransferSessionId>.Failure(new DomainError("CHANNEL_NOT_FOUND", "Transfer channel was not found in the persona's own channel repository."));
            }

            recipients = groupChannel.Members
                .Where(m => m.Id != PublicIdentityId)
                .Select(m => m.Id)
                .ToList();
            isGroupTransfer = true;
        }

        var ftHandler = scope.ServiceProvider.GetRequiredService<IFileTransferActionHandler>();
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
    }

    public async Task<DomainResult> AcceptFileTransferAsync(TransferSessionId sessionId, RootDirectoryPath destinationFolder, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var ftHandler = scope.ServiceProvider.GetRequiredService<IFileTransferActionHandler>();
        return await ftHandler.AcceptTransferAsync(sessionId, destinationFolder, ct: ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> PauseFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var ftHandler = scope.ServiceProvider.GetRequiredService<IFileTransferActionHandler>();
        return await ftHandler.PauseTransferAsync(sessionId, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> ResumeFileTransferAsync(TransferSessionId sessionId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var ftHandler = scope.ServiceProvider.GetRequiredService<IFileTransferActionHandler>();
        return await ftHandler.ResumeTransferAsync(sessionId, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> CancelFileTransferAsync(TransferSessionId sessionId, TransferTerminationReason reason, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var ftHandler = scope.ServiceProvider.GetRequiredService<IFileTransferActionHandler>();
        return await ftHandler.CancelTransferAsync(sessionId, reason, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TransferSessionReadModel>> GetFileTransfersAsync(CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var queryService = scope.ServiceProvider.GetRequiredService<IFileTransferQueryService>();
        return await queryService.GetAllTransfersAsync(ct).ConfigureAwait(false);
    }

    public async Task<DomainResult<ChannelId>> CreateGroupAsync(string title, RelayEndpoint relay, IReadOnlyList<PublicIdentityId> members, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();

        var result = await lifecycle.CreateGroupAsync(
            new CreateGroupCommand(PublicIdentityId, title, relay, members), ct).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            var timeProvider = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
            _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, result.Value!, timeProvider.UtcNow));
        }

        return result;
    }

    public async Task<IReadOnlyList<PendingGroupInviteReadModel>> GetPendingGroupInvitesAsync(CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var inviteRepo = scope.ServiceProvider.GetRequiredService<IGroupInvitationRepository>();
        var contactRepo = scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();

        var pending = await inviteRepo.GetAllPendingAsync(ct).ConfigureAwait(false);
        var result = new List<PendingGroupInviteReadModel>();

        foreach (var inv in pending)
        {
            if (inv.InviterId == PublicIdentityId)
            {
                continue;
            }

            var contact = await contactRepo.GetByPeerIdAsync(PublicIdentityId, inv.InviterId, ct).ConfigureAwait(false);
            var inviterName = contact?.Nickname.Value ?? ("#" + inv.InviterId.ToString()[..8]);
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
    }

    public async Task<DomainResult> AcceptGroupInviteAsync(string invitationId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var inviteRepo = scope.ServiceProvider.GetRequiredService<IGroupInvitationRepository>();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();

        var invId = new InvitationId(invitationId);
        var invitation = await inviteRepo.GetByIdAsync(invId, ct).ConfigureAwait(false);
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
    }

    public async Task<DomainResult> DeclineGroupInviteAsync(string invitationId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var inviteRepo = scope.ServiceProvider.GetRequiredService<IGroupInvitationRepository>();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();

        var invId = new InvitationId(invitationId);
        var invitation = await inviteRepo.GetByIdAsync(invId, ct).ConfigureAwait(false);
        if (invitation == null)
        {
            return DomainResult.Failure(new DomainError("INVITATION_NOT_FOUND", "Group invitation was not found."));
        }

        return await lifecycle.DeclineGroupInvitationAsync(
            new DeclineGroupInvitationCommand(invId, PublicIdentityId), ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> AcceptGroupInviteAsync(ChannelId channelId, string groupName, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var inviteRepo = scope.ServiceProvider.GetRequiredService<IGroupInvitationRepository>();

        var pendingInvites = await inviteRepo.GetAllPendingAsync(ct).ConfigureAwait(false);
        var invite = pendingInvites.FirstOrDefault(i => i.TargetGroupChannelId == channelId || string.Equals(i.GroupName, groupName, StringComparison.OrdinalIgnoreCase));
        if (invite == null)
        {
            return DomainResult.Failure(new DomainError("INVITATION_NOT_FOUND", $"No pending group invitation found for group '{groupName}'."));
        }

        return await AcceptGroupInviteAsync(invite.InvitationId.Value, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> SendGroupMessageAsync(ChannelId channelId, string text, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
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
    }

    public async Task<DomainResult> EvictGroupMemberAsync(ChannelId channelId, PublicIdentityId memberToEvict, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();

        var result = await lifecycle.EvictGroupMemberAsync(
            new EvictGroupMemberCommand(channelId, PublicIdentityId, memberToEvict), ct).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
        }

        return result;
    }

    public async Task<DomainResult> ChangeGroupMemberRoleAsync(ChannelId channelId, PublicIdentityId targetMemberId, Percolator.Domain.Channels.ValueObjects.ChannelRole newRole, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();
        var result = await lifecycle.ChangeMemberRoleAsync(
            new ChangeGroupMemberRoleCommand(channelId, PublicIdentityId, targetMemberId, newRole), ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
        }
        return result;
    }

    public async Task<DomainResult<Percolator.Apps.Chat.Features.GroupInvitations.InvitationId>> InviteGroupMemberAsync(ChannelId channelId, PublicIdentityId inviteeId, Percolator.Domain.Channels.ValueObjects.ChannelRole role = Percolator.Domain.Channels.ValueObjects.ChannelRole.Member, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();
        var result = await lifecycle.InviteGroupMemberAsync(
            new InviteGroupMemberCommand(channelId, PublicIdentityId, inviteeId, role), ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
        }
        return result;
    }

    public async Task<DomainResult> UpdateOwnGroupProfileAsync(ChannelId channelId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();
        var result = await lifecycle.UpdateOwnMemberProfileAsync(
            new UpdateOwnGroupProfileCommand(channelId, PublicIdentityId), ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
        }
        return result;
    }

    public async Task<DomainResult> RenameGroupAsync(ChannelId channelId, string newTitle, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IGroupLifecycleService>();

        var result = await lifecycle.RenameGroupAsync(
            new RenameGroupCommand(channelId, PublicIdentityId, newTitle), ct).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, DateTimeOffset.UtcNow));
        }

        return result;
    }

    public async Task<ulong?> GetGroupEpochAsync(ChannelId channelId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var credRepo = scope.ServiceProvider.GetRequiredService<IGroupCredentialsRepository>();

        var group = await channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
        if (group == null)
        {
            return null;
        }

        // Epoch is only meaningful for members who can still decrypt: active members.
        var self = group.Members.FirstOrDefault(m => m.Id == PublicIdentityId);
        if (self == null || self.State is not MembershipState.Active)
        {
            return null;
        }

        var cred = await credRepo.GetAsync(channelId, ct).ConfigureAwait(false);
        return cred?.CurrentEpoch.Value;
    }

    public async Task<IReadOnlyList<GroupMemberReadModel>> GetGroupMembersAsync(ChannelId channelId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var memberQuery = scope.ServiceProvider.GetRequiredService<IGroupMemberQueryService>();
        return await memberQuery.GetGroupMembersAsync(channelId, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> IntroducePeersAsync(ChannelId channelId, PublicIdentityId peerA, PublicIdentityId peerB, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var contactRepo = scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();

        var contact = await contactRepo.GetByPeerIdAsync(PublicIdentityId, peerB, ct).ConfigureAwait(false);
        var candidateDisplayName = contact?.Nickname.Value ?? peerB.ToString()[..8];
        var forwardChannelId = (await channelRepo.GetDirectByPeerAsync(PublicIdentityId, peerB, ct).ConfigureAwait(false))?.Id;

        var command = new RequestIntroductionConsentCommand(
            channelId,
            PublicIdentityId,
            peerB,
            candidateDisplayName,
            forwardChannelId);
        var result = await chatService.RequestIntroductionConsentAsync(command, ct).ConfigureAwait(false);
        return result.IsSuccess ? DomainResult.Success() : DomainResult.Failure(result.Error);
    }

    public async Task<DomainResult> RespondToIntroductionConsentAsync(IntroductionConsentId consentId, bool accept, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        var command = new RespondToIntroductionConsentCommand(consentId, accept);
        return await chatService.RespondToIntroductionConsentAsync(command, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> RerollProfileAsync(string? newDisplayName = null, CancellationToken ct = default)
    {
        var targetName = newDisplayName ?? DisplayName;
        _personaHost.UpdateProfile(targetName, IdenticonPng);
        var res = await _personaHost.PublishProfileAsync(advanceRevision: true, ct).ConfigureAwait(false);
        _events.OnNext(new PersonaProfileUpdatedEvent(PublicIdentityId, targetName, IdenticonPng, DateTimeOffset.UtcNow));
        return res;
    }

    public async Task<string?> GetPeerProfileDisplayNameAsync(PublicIdentityId peerId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var profileQuery = scope.ServiceProvider.GetRequiredService<IPeerProfileQueryService>();
        var profile = await profileQuery.GetProfileAsync(PublicIdentityId, peerId, ct).ConfigureAwait(false);
        return profile?.DisplayName;
    }

    private async Task<byte[]?> GetAvatarPngCachedAsync(
        IPeerProfileQueryService profileQuery, PublicIdentityId peerId, CancellationToken ct)
    {
        try
        {
            var profile = await profileQuery.GetProfileAsync(PublicIdentityId, peerId, ct).ConfigureAwait(false);
            if (profile is null)
            {
                return null;
            }

            if (_avatarCache.TryGet(peerId, profile.Revision, out var cached))
            {
                return cached;
            }

            var png = await profileQuery.GetAvatarAsync(PublicIdentityId, peerId, ct).ConfigureAwait(false);
            if (png is not null)
            {
                // No negative caching: a null result can mean "no avatar", "blob not yet
                // downloaded", or "snapshot not yet persisted" — none are safe to pin for a
                // whole revision. The next read retries the cache gate.
                _avatarCache.Set(peerId, profile.Revision, png);
            }

            return png;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Avatar decoration is best-effort: a query failure must not fail the enclosing
            // roster/request/transcript read.
            var logger = _personaHost.Services.GetService<ILogger<PersonaNodeFacade>>();
            logger?.LogWarning(ex, "Failed to resolve avatar for peer {PeerId}; rendering without avatar.", peerId);
            return null;
        }
    }

    public async Task<PersonaCryptoStateReadModel> GetCryptoStateAsync(CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var preKeyStore = scope.ServiceProvider.GetRequiredService<IPrivatePreKeyStore>();

        var opkCount = await preKeyStore.CountAvailableOneTimePreKeysAsync(PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
        var currentSpk = await preKeyStore.GetSignedPreKeyAsync(PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);

        var spkHex = currentSpk != null ? Convert.ToHexString(currentSpk.PublicKey.Span) : Convert.ToHexString(_personaHost.SignedPreKeyPublic.Span);
        var spkId = currentSpk != null ? (int)currentSpk.KeyId.Value : 1;

        var pqOpkCount = await preKeyStore.CountAvailablePqOneTimePreKeysAsync(PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
        var currentPqSpk = await preKeyStore.GetPqSignedPreKeyAsync(PublicIdentityId, DeviceId.Primary, cancellationToken: ct).ConfigureAwait(false);
        var pqSpkId = currentPqSpk != null ? (int)currentPqSpk.KeyId.Value : 0;

        return new PersonaCryptoStateReadModel(
            Convert.ToHexString(_personaHost.IdentityPublicKey.Span),
            spkHex,
            spkId,
            opkCount,
            1,
            pqOpkCount,
            pqSpkId);
    }

    public async Task<DomainResult> RotateSignedPreKeyAsync(CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var preKeyStore = scope.ServiceProvider.GetRequiredService<IPrivatePreKeyStore>();
        var crypto = scope.ServiceProvider.GetRequiredService<ICryptoEngine>();

        var (newSpkPriv, newSpkPub) = crypto.GenerateEphemeralKeyPair();
        var sigBytes = crypto.SignEd25519(_personaHost.IdentityPrivateKey.Span, newSpkPub.Span);
        var newSig = DeviceLinkProof.FromSpan(sigBytes);

        await preKeyStore.StoreSignedPreKeyAsync(PublicIdentityId, DeviceId.Primary, newSpkPriv, newSpkPub, newSig, ct).ConfigureAwait(false);

        var relayRepo = scope.ServiceProvider.GetRequiredService<IRelayRegistrationRepository>();
        var provisioner = scope.ServiceProvider.GetRequiredService<IRelayMailboxProvisioner>();
        var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
        var regs = await relayRepo.GetByOwnerIdentityAsync(PublicIdentityId, ct).ConfigureAwait(false);
        foreach (var reg in regs)
        {
            var tokensResult = await relayDirectory.GetMailboxTokensAsync(PublicIdentityId, DeviceId.Primary, reg.Id, ct).ConfigureAwait(false);
            if (tokensResult.IsSuccess)
            {
                await provisioner.PublishPreKeyBundleAsync(PublicIdentityId, DeviceId.Primary, reg.Endpoint, tokensResult.Value!, 0u, 0u, ct).ConfigureAwait(false);
            }
        }

        _events.OnNext(new PersonaCryptoStateChangedEvent(PublicIdentityId, DateTimeOffset.UtcNow));
        return DomainResult.Success();
    }

    public async Task<DomainResult> ReplenishOneTimePreKeysAsync(CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var relayRepo = scope.ServiceProvider.GetRequiredService<IRelayRegistrationRepository>();
        var regs = await relayRepo.GetByOwnerIdentityAsync(PublicIdentityId, ct).ConfigureAwait(false);

        if (regs.Count > 0)
        {
            var provisioner = scope.ServiceProvider.GetRequiredService<IRelayMailboxProvisioner>();
            var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
            foreach (var reg in regs)
            {
                var tokensResult = await relayDirectory.GetMailboxTokensAsync(PublicIdentityId, DeviceId.Primary, reg.Id, ct).ConfigureAwait(false);
                if (tokensResult.IsSuccess)
                {
                    await provisioner.PublishPreKeyBundleAsync(PublicIdentityId, DeviceId.Primary, reg.Endpoint, tokensResult.Value!, 25u, 25u, ct).ConfigureAwait(false);
                }
            }
        }
        else
        {
            var preKeyStore = scope.ServiceProvider.GetRequiredService<IPrivatePreKeyStore>();
            var crypto = scope.ServiceProvider.GetRequiredService<ICryptoEngine>();
            var startId = await preKeyStore.GetNextOneTimePreKeyIdAsync(PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
            var keys = new List<OneTimePreKeyMaterial>(25);
            for (uint i = 0; i < 25; i++)
            {
                var (opkPriv, opkPub) = crypto.GenerateEphemeralKeyPair();
                keys.Add(new OneTimePreKeyMaterial(startId + i, opkPriv, opkPub));
            }
            await preKeyStore.StoreOneTimePreKeysAsync(PublicIdentityId, DeviceId.Primary, keys, ct).ConfigureAwait(false);

            var pqStartId = (await preKeyStore.GetNextPqPreKeyIdAsync(PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false)).Value;
            var pqKeys = new List<PqPreKeyMaterial>(25);
            for (uint i = 0; i < 25; i++)
            {
                var (pqPriv, pqPub) = crypto.GeneratePqPreKeyPair();
                var pqSig = crypto.SignEd25519(_personaHost.IdentityPrivateKey.Span, pqPub.Span);
                pqKeys.Add(new PqPreKeyMaterial(new PqPreKeyId(pqStartId + i), pqPriv, pqPub, DeviceLinkProof.FromSpan(pqSig)));
            }
            await preKeyStore.StorePqOneTimePreKeysAsync(PublicIdentityId, DeviceId.Primary, pqKeys, ct).ConfigureAwait(false);
        }

        _events.OnNext(new PersonaCryptoStateChangedEvent(PublicIdentityId, DateTimeOffset.UtcNow));
        return DomainResult.Success();
    }
}
