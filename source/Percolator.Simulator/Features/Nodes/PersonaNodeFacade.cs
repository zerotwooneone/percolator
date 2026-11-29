using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Percolator.Application.Channels.Events;
using Percolator.Application.Connections;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Egress;
using Percolator.Application.Handshake;
using Percolator.Application.Ingress;
using Percolator.Application.Invitations;
using Percolator.Application.Ports;
using Percolator.Application.Profiles.Events;
using Percolator.Application.Routing;
using Percolator.Application.Services;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Apps.FileTransfer.Domain.Common;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Features.IngressControl;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Google.Protobuf;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport;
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
                Convert.ToHexString(_personaHost.MailboxRoutingToken.ToByteArray()),
                IsDrainStreamActive: isBound && _personaHost.IsListening.CurrentValue,
                PendingEnvelopeCount: 0));
        }

        return list;
    }

    public async Task<DomainResult> LinkExchangeAsync(RelayEndpoint endpoint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        using var scope = _personaHost.Services.CreateScope();
        var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
        var relayIdentityId = new PublicIdentityId(Guid.NewGuid());
        var regResult = await relayDirectory.RegisterRemoteRelayAsync(relayIdentityId, endpoint, ct: ct).ConfigureAwait(false);
        if (regResult.IsFailure && regResult.Error.Code != "RELAY_ALREADY_REGISTERED")
        {
            return DomainResult.Failure(regResult.Error);
        }

        var linkResult = await relayDirectory.LinkIdentityAsync(
            relayIdentityId, PublicIdentityId, _personaHost.MailboxRoutingToken, _personaHost.MailboxDrainToken, ct).ConfigureAwait(false);
        if (linkResult.IsFailure)
        {
            return DomainResult.Failure(linkResult.Error);
        }

        var provResult = await relayDirectory.EnsureMailboxProvisionedAsync(relayIdentityId, PublicIdentityId, ct).ConfigureAwait(false);
        if (provResult.IsFailure)
        {
            return DomainResult.Failure(provResult.Error);
        }

        var provisioner = scope.ServiceProvider.GetRequiredService<IRelayMailboxProvisioner>();
        var tokensResult = await relayDirectory.GetMailboxTokensAsync(PublicIdentityId, relayIdentityId, ct).ConfigureAwait(false);
        if (tokensResult.IsSuccess)
        {
            await provisioner.PublishPreKeyBundleAsync(PublicIdentityId, DeviceId.Primary, endpoint, tokensResult.Value!, 0u, ct).ConfigureAwait(false);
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

        await relayDirectory.UnlinkIdentityAsync(target.RelayIdentityId, PublicIdentityId, ct).ConfigureAwait(false);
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

        var payload = new PeerInvitationPayload(
            PublicIdentityId,
            _personaHost.IdentityPublicKey,
            endpoint,
            _personaHost.MailboxRoutingToken);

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

        return contacts
            .Where(c => c.State == ContactState.PendingApproval)
            .Select(c => new PendingInboundRequestReadModel(c.RemotePeerId, c.Nickname.Value, c.CreatedAtUtc))
            .ToList();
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
        try
        {
            var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
            var directChannel = await channelRepo.GetDirectByPeerAsync(PublicIdentityId, requesterId, ct).ConfigureAwait(false);
            if (directChannel?.RelayEndpoint != null)
            {
                var relayDir = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
                var relayList = await relayDir.ListAsync(ct).ConfigureAwait(false);
                var matchingRelay = relayList.FirstOrDefault(r => r.Endpoint == directChannel.RelayEndpoint);
                if (matchingRelay != null)
                {
                    var triadResult = await relayDir.GetMailboxTokensAsync(PublicIdentityId, matchingRelay.RelayIdentityId, ct).ConfigureAwait(false);
                    if (triadResult.IsSuccess && triadResult.Value != null)
                    {
                        var idKeyStore = scope.ServiceProvider.GetRequiredService<ILocalIdentityKeyStore>();
                        var cryptoEngine = scope.ServiceProvider.GetRequiredService<ICryptoEngine>();
                        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();

                        var profileKey = await idKeyStore.GetProfileKeyAsync(PublicIdentityId, ct).ConfigureAwait(false);
                        var pubKey = await idKeyStore.GetIdentityPublicKeyAsync(PublicIdentityId, ct).ConfigureAwait(false);

                        if (profileKey != null && pubKey != null)
                        {
                            var blindedLocator = BlindedProfileLocator.Derive(pubKey, profileKey, cryptoEngine);
                            var cmd = new ShareProfileCapabilityCommand(
                                directChannel.Id,
                                PublicIdentityId,
                                requesterId,
                                DeviceId.Primary,
                                profileKey,
                                blindedLocator,
                                triadResult.Value.RoutingToken,
                                1u,
                                DeliveryRoute.RelayedOneToOne,
                                AuthorPublicKey: pubKey,
                                SourceEndpoint: directChannel.RelayEndpoint.Value,
                                SourceType: ProfileSourceType.Relay);

                            await chatService.ShareProfileCapabilityAsync(cmd, ct).ConfigureAwait(false);
                        }
                    }
                }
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
            return summaries.Select(c => new ConversationSummaryReadModel(
                c.ChannelId,
                c.Title,
                IsGroup: c.Kind == ConversationChannelKind.Group,
                UnreadCount: c.UnreadCount,
                LastMessageSnippet: c.LastMessageSnippet,
                LastMessageTimeUtc: c.LastActivityTimestampUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)c.LastActivityTimestampUnixMs) : null)).ToList();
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

        return transcript.Select(m => new ChatMessageReadModel(
            m.MessageId,
            channelId,
            m.AuthorId,
            m.AuthorId == PublicIdentityId ? DisplayName : m.AuthorId.ToString()[..8],
            m.Content,
            DateTimeOffset.FromUnixTimeMilliseconds((long)m.TimestampUnixMs),
            IsOutgoing: m.AuthorId == PublicIdentityId,
            CryptoBadgeText: "[Double Ratchet: Active]",
            Reactions: m.Reactions.GroupBy(r => r).ToDictionary(g => g.Key, g => g.Count()))).ToList();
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
            text,
            ExpireAfterSeconds: (int?)(expireAfter?.TotalSeconds));
        var result = await chatService.SendMessageAsync(command, ct).ConfigureAwait(false);
        if (result.IsFailure) return DomainResult.Failure(result.Error);

        _events.OnNext(new PersonaMessageReceivedEvent(PublicIdentityId, channelId, result.Value.Value, DateTimeOffset.UtcNow));
        return DomainResult.Success();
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

    public async Task<DomainResult<ChannelId>> CreateGroupAsync(string title, RelayEndpoint relay, IReadOnlyList<PublicIdentityId> members, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var timeProvider = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        var channelId = ChannelId.New();

        // 1. Creator's own routing token on this relay
        var initialRoutingTokens = new List<BlindedRoutingToken>
        {
            _personaHost.MailboxRoutingToken
        };

        // 2. Resolve members' routing tokens on this relay from local routing repository (zero cross-host RAM peeking!)
        var routingRepo = scope.ServiceProvider.GetRequiredService<IPeerMailboxRoutingRepository>();
        foreach (var memberId in members.Where(m => m != PublicIdentityId))
        {
            var route = await routingRepo.GetRouteForExchangeAsync(memberId, relay, timeProvider.UtcNow, ct).ConfigureAwait(false);
            if (route != null)
            {
                initialRoutingTokens.Add(route.RoutingToken);
            }
        }

        // 3. Register group on Relay via real loopback gRPC endpoint (Rule 13: Zero In-Process Transport Bypasses)
        var channelFactory = scope.ServiceProvider.GetRequiredService<IPeerGrpcChannelFactory>();
        var grpcChannel = channelFactory.GetOrCreateChannel(relay.ToUri());
        var client = new AnonymousGroupRelayService.AnonymousGroupRelayServiceClient(grpcChannel);

        var createReq = new CreateGroupRequest
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            EncryptedGenesisBlob = ByteString.CopyFrom(new byte[128]),
            ZkPublicParams = ByteString.CopyFrom(new byte[64])
        };
        foreach (var token in initialRoutingTokens)
        {
            createReq.InitialRoutingTokens.Add(ByteString.CopyFrom(token.ToByteArray()));
        }

        var createResp = await client.CreateGroupAsync(createReq, cancellationToken: ct).ConfigureAwait(false);
        if (!createResp.Created)
        {
            return DomainResult<ChannelId>.Failure(new DomainError("RELAY_GROUP_CREATION_REJECTED", $"Relay rejected group creation for {channelId}"));
        }

        // 4. Persist genesis GroupCredentials & register relay
        var credRepo = scope.ServiceProvider.GetRequiredService<IGroupCredentialsRepository>();
        var cred = GroupCredentials.CreateGenesis(
            channelId,
            GroupMasterKey.FromSpan(new byte[32]),
            AuthCredentialMacBytes.FromSpan(new byte[64])).Value!;
        await credRepo.SaveAsync(cred, ct).ConfigureAwait(false);

        var relayResolver = scope.ServiceProvider.GetService<IChannelRelayResolver>();
        if (relayResolver is ChannelRelayResolver crr)
        {
            crr.RegisterRelayForChannel(channelId, relay.ToUri());
        }

        // 5. Persist GroupChannel
        var channel = GroupChannel.CreateGenesis(channelId, PublicIdentityId, title, timeProvider, relay);
        if (channel.IsFailure)
        {
            return DomainResult<ChannelId>.Failure(channel.Error);
        }

        await channelRepo.SaveGroupAsync(channel.Value, ct).ConfigureAwait(false);

        // 6. Distribute creator SenderKey
        var groupKeyDist = scope.ServiceProvider.GetRequiredService<IGroupKeyDistributionService>();
        var distResult = await groupKeyDist.DistributeSenderKeyAsync(channelId, PublicIdentityId, DeviceId.Primary, members, ct).ConfigureAwait(false);
        if (distResult.IsFailure)
        {
            return DomainResult<ChannelId>.Failure(distResult.Error);
        }

        // 7. Send group invitation over pairwise 1:1 direct channel to each invitee
        var groupInviteService = scope.ServiceProvider.GetRequiredService<GroupInvitationService>();
        var allMembers = members.Concat(new[] { PublicIdentityId }).Distinct().ToList();

        foreach (var memberId in members.Where(m => m != PublicIdentityId))
        {
            var directChan = await channelRepo.GetDirectByPeerAsync(PublicIdentityId, memberId, ct).ConfigureAwait(false);
            if (directChan != null)
            {
                var inviteDto = new GroupInvitationDto(
                    InvitationId.New(),
                    channelId,
                    title,
                    PublicIdentityId,
                    relay.ToString(),
                    (ulong)timeProvider.UtcNow.AddDays(7).ToUnixTimeMilliseconds(),
                    allMembers);

                await groupInviteService.SendInvitationAsync(
                    inviteDto,
                    directChan.Id,
                    memberId,
                    DeviceId.Primary,
                    DeliveryRoute.RelayedOneToOne,
                    ct).ConfigureAwait(false);
            }
        }

        _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, channelId, timeProvider.UtcNow));
        return DomainResult<ChannelId>.Success(channelId);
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
        var groupService = scope.ServiceProvider.GetRequiredService<GroupInvitationService>();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();

        var invId = new InvitationId(invitationId);
        var invitation = await inviteRepo.GetByIdAsync(invId, ct).ConfigureAwait(false);
        if (invitation == null)
        {
            return DomainResult.Failure(new DomainError("INVITATION_NOT_FOUND", "Group invitation was not found."));
        }

        var directChan = await channelRepo.GetDirectByPeerAsync(PublicIdentityId, invitation.InviterId, ct).ConfigureAwait(false);
        if (directChan == null)
        {
            return DomainResult.Failure(new DomainError("DIRECT_CHANNEL_NOT_FOUND", "Direct channel to inviter was not found."));
        }

        var result = await groupService.AcceptInvitationAsync(
            invId,
            PublicIdentityId,
            DeviceId.Primary,
            directChan.Id,
            DeliveryRoute.RelayedOneToOne,
            ct).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            var credRepo = scope.ServiceProvider.GetRequiredService<IGroupCredentialsRepository>();
            var existingCred = await credRepo.GetAsync(invitation.TargetGroupChannelId, ct).ConfigureAwait(false);
            if (existingCred == null)
            {
                var cred = GroupCredentials.CreateGenesis(
                    invitation.TargetGroupChannelId,
                    GroupMasterKey.FromSpan(new byte[32]),
                    AuthCredentialMacBytes.FromSpan(new byte[64])).Value!;
                await credRepo.SaveAsync(cred, ct).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(invitation.RelayEndpoint))
            {
                var relayResolver = scope.ServiceProvider.GetService<IChannelRelayResolver>();
                if (relayResolver is ChannelRelayResolver crr)
                {
                    var ep = RelayEndpoint.Parse(invitation.RelayEndpoint);
                    crr.RegisterRelayForChannel(invitation.TargetGroupChannelId, ep.ToUri());
                }
            }

            var groupKeyDist = scope.ServiceProvider.GetRequiredService<IGroupKeyDistributionService>();
            var allOtherMembers = (invitation.InitialMembers ?? new List<PublicIdentityId>())
                .Concat(new[] { invitation.InviterId })
                .Where(m => m != PublicIdentityId)
                .Distinct()
                .ToList();
            if (allOtherMembers.Count > 0)
            {
                await groupKeyDist.DistributeSenderKeyAsync(invitation.TargetGroupChannelId, PublicIdentityId, DeviceId.Primary, allOtherMembers, ct).ConfigureAwait(false);
            }

            _events.OnNext(new PersonaChannelUpdatedEvent(PublicIdentityId, invitation.TargetGroupChannelId, DateTimeOffset.UtcNow));
        }

        return result;
    }

    public async Task<DomainResult> DeclineGroupInviteAsync(string invitationId, CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var inviteRepo = scope.ServiceProvider.GetRequiredService<IGroupInvitationRepository>();
        var groupService = scope.ServiceProvider.GetRequiredService<GroupInvitationService>();
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();

        var invId = new InvitationId(invitationId);
        var invitation = await inviteRepo.GetByIdAsync(invId, ct).ConfigureAwait(false);
        if (invitation == null)
        {
            return DomainResult.Failure(new DomainError("INVITATION_NOT_FOUND", "Group invitation was not found."));
        }

        var directChan = await channelRepo.GetDirectByPeerAsync(PublicIdentityId, invitation.InviterId, ct).ConfigureAwait(false);
        if (directChan == null)
        {
            return DomainResult.Failure(new DomainError("DIRECT_CHANNEL_NOT_FOUND", "Direct channel to inviter was not found."));
        }

        return await groupService.DeclineInvitationAsync(
            invId,
            PublicIdentityId,
            DeviceId.Primary,
            directChan.Id,
            DeliveryRoute.RelayedOneToOne,
            ct).ConfigureAwait(false);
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
        var senderKeyRepo = scope.ServiceProvider.GetRequiredService<IGroupSenderKeyRepository>();
        var ratchet = await senderKeyRepo.GetSenderKeyRatchetAsync(channelId, PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
        if (ratchet == null)
        {
            var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
            var group = await channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
            var others = group?.Members.Where(m => m.Id != PublicIdentityId).Select(m => m.Id).ToList() ?? new List<PublicIdentityId>();
            var groupKeyDist = scope.ServiceProvider.GetRequiredService<IGroupKeyDistributionService>();
            await groupKeyDist.DistributeSenderKeyAsync(channelId, PublicIdentityId, DeviceId.Primary, others, ct).ConfigureAwait(false);
        }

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
        var channelRepo = scope.ServiceProvider.GetRequiredService<IChannelRepository>();
        var channel = await channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
        if (channel == null) return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Channel not found."));

        var relay = channel.RelayEndpoint;
        if (relay != null)
        {
            var channelFactory = scope.ServiceProvider.GetRequiredService<IPeerGrpcChannelFactory>();
            var grpcChannel = channelFactory.GetOrCreateChannel(relay.ToUri());
            var client = new AnonymousGroupRelayService.AnonymousGroupRelayServiceClient(grpcChannel);

            var credRepo = scope.ServiceProvider.GetRequiredService<IGroupCredentialsRepository>();
            var cred = await credRepo.GetAsync(channelId, ct).ConfigureAwait(false);
            uint currentEpoch = cred?.CurrentEpoch.Value ?? 1;

            var zkEngine = scope.ServiceProvider.GetRequiredService<IZkProofEngine>();
            Span<byte> readChallenge = stackalloc byte[32];
            RelayGroupLedger.ComputeReadChallenge(channelId, new EpochNumber(currentEpoch), readChallenge);
            var readProof = zkEngine.GenerateGroupPresentation(currentEpoch, readChallenge, ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty);

            var stateResponse = await client.FetchGroupStateAsync(new FetchGroupStateRequest
            {
                ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
                ZkPresentationProof = ByteString.CopyFrom(readProof.Span)
            }, cancellationToken: ct).ConfigureAwait(false);

            var remainingTokens = new HashSet<BlindedRoutingToken>
            {
                _personaHost.MailboxRoutingToken
            };

            var routingRepo = scope.ServiceProvider.GetRequiredService<IPeerMailboxRoutingRepository>();
            var timeProvider = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
            var remainingMembers = channel.Members.Select(m => m.Id).Where(m => m != memberToEvict && m != PublicIdentityId);
            foreach (var m in remainingMembers)
            {
                var route = await routingRepo.GetRouteForExchangeAsync(m, relay, timeProvider.UtcNow, ct).ConfigureAwait(false);
                if (route != null) remainingTokens.Add(route.RoutingToken);
            }

            Span<byte> challenge = stackalloc byte[32];
            var newBlob = EncryptedEntriesBlob.FromSpan(stateResponse.EncryptedRosterBlob.Span);
            RelayGroupLedger.ComputeMutationChallenge(newBlob, remainingTokens, challenge);
            var proof = zkEngine.GenerateGroupPresentation(stateResponse.CurrentEpoch, challenge, ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty);

            var mutationReq = new CommitRosterMutationRequest
            {
                ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
                BaseEpoch = stateResponse.CurrentEpoch,
                NewRosterBlob = stateResponse.EncryptedRosterBlob,
                ZkPresentationProof = ByteString.CopyFrom(proof.Span)
            };

            foreach (var token in remainingTokens)
            {
                mutationReq.NewRoutingTokens.Add(ByteString.CopyFrom(token.ToByteArray()));
            }

            var response = await client.CommitRosterMutationAsync(mutationReq, cancellationToken: ct).ConfigureAwait(false);
            if (!response.Committed)
            {
                return DomainResult.Failure(new DomainError("ROSTER_MUTATION_REJECTED", $"Relay rejected roster mutation for {channelId}"));
            }

            if (cred != null)
            {
                cred.UpdateEpoch(new EpochNumber(response.NewEpoch));
                await credRepo.SaveAsync(cred, ct).ConfigureAwait(false);
            }
        }

        var groupKeyDist = scope.ServiceProvider.GetRequiredService<IGroupKeyDistributionService>();
        var remaining = channel.Members.Select(m => m.Id).Where(m => m != memberToEvict && m != PublicIdentityId).ToList();
        return await groupKeyDist.DistributeSenderKeyAsync(channelId, PublicIdentityId, DeviceId.Primary, remaining, ct).ConfigureAwait(false);
    }

    public async Task<DomainResult> IntroducePeersAsync(ChannelId channelId, PublicIdentityId peerA, PublicIdentityId peerB, CancellationToken ct = default)
    {
        return await Task.FromResult(DomainResult.Success());
    }

    public async Task<DomainResult> RespondToIntroductionConsentAsync(Guid consentId, bool accept, CancellationToken ct = default)
    {
        return await Task.FromResult(DomainResult.Success());
    }

    public async Task<DomainResult> RerollProfileAsync(string? newDisplayName = null, CancellationToken ct = default)
    {
        var targetName = newDisplayName ?? DisplayName;
        _personaHost.UpdateProfile(targetName, IdenticonPng);
        var res = await _personaHost.PublishProfileAsync(ct).ConfigureAwait(false);
        _events.OnNext(new PersonaProfileUpdatedEvent(PublicIdentityId, targetName, IdenticonPng, DateTimeOffset.UtcNow));
        return res;
    }

    public async Task<PersonaCryptoStateReadModel> GetCryptoStateAsync(CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var preKeyStore = scope.ServiceProvider.GetRequiredService<IPrivatePreKeyStore>();

        var opkCount = await preKeyStore.CountAvailableOneTimePreKeysAsync(PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
        var currentSpk = await preKeyStore.GetSignedPreKeyAsync(PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);

        var spkHex = currentSpk != null ? Convert.ToHexString(currentSpk.PublicKey.Span) : Convert.ToHexString(_personaHost.SignedPreKeyPublic.Span);
        var spkId = currentSpk != null ? (int)currentSpk.KeyId.Value : 1;

        return new PersonaCryptoStateReadModel(
            Convert.ToHexString(_personaHost.IdentityPublicKey.Span),
            spkHex,
            spkId,
            opkCount,
            1);
    }

    public async Task<DomainResult> RotateSignedPreKeyAsync(CancellationToken ct = default)
    {
        using var scope = _personaHost.Services.CreateScope();
        var preKeyStore = scope.ServiceProvider.GetRequiredService<IPrivatePreKeyStore>();
        var crypto = new Percolator.Infrastructure.Security.SignalCryptoEngine(new Percolator.Infrastructure.Security.CryptographyOptions());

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
            var tokensResult = await relayDirectory.GetMailboxTokensAsync(PublicIdentityId, reg.Id, ct).ConfigureAwait(false);
            if (tokensResult.IsSuccess)
            {
                await provisioner.PublishPreKeyBundleAsync(PublicIdentityId, DeviceId.Primary, reg.Endpoint, tokensResult.Value!, 0u, ct).ConfigureAwait(false);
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
                var tokensResult = await relayDirectory.GetMailboxTokensAsync(PublicIdentityId, reg.Id, ct).ConfigureAwait(false);
                if (tokensResult.IsSuccess)
                {
                    await provisioner.PublishPreKeyBundleAsync(PublicIdentityId, DeviceId.Primary, reg.Endpoint, tokensResult.Value!, 25u, ct).ConfigureAwait(false);
                }
            }
        }
        else
        {
            var preKeyStore = scope.ServiceProvider.GetRequiredService<IPrivatePreKeyStore>();
            var crypto = new Percolator.Infrastructure.Security.SignalCryptoEngine(new Percolator.Infrastructure.Security.CryptographyOptions());
            var startId = await preKeyStore.GetNextOneTimePreKeyIdAsync(PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
            var keys = new List<OneTimePreKeyMaterial>(25);
            for (uint i = 0; i < 25; i++)
            {
                var (opkPriv, opkPub) = crypto.GenerateEphemeralKeyPair();
                keys.Add(new OneTimePreKeyMaterial(startId + i, opkPriv, opkPub));
            }
            await preKeyStore.StoreOneTimePreKeysAsync(PublicIdentityId, DeviceId.Primary, keys, ct).ConfigureAwait(false);
        }

        _events.OnNext(new PersonaCryptoStateChangedEvent(PublicIdentityId, DateTimeOffset.UtcNow));
        return DomainResult.Success();
    }
}
