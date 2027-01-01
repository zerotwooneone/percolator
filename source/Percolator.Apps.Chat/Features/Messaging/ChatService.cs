using System.Security.Cryptography;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Apps.Chat.Features.Messaging;

public sealed class ChatService : IChatService
{
    private readonly IChatMessageRepository _chatRepo;
    private readonly IChannelRepository _channelRepo;
    private readonly IPayloadSender _payloadSender;
    private readonly IPayloadSerializer _serializer;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IBlobStorageService _blobStorage;
    private readonly IPeerIntroductionConsentRepository _introConsentRepo;
    private readonly IPeerInvitationService _invitationService;
    private readonly IPeerContactRepository _contactRepo;
    private readonly IPeerConnectionService _peerConnectionService;
    private readonly IEventPublisher _eventPublisher;

    public ChatService(
        IChatMessageRepository chatRepo,
        IChannelRepository channelRepo,
        IPayloadSender payloadSender,
        IPayloadSerializer serializer,
        IDateTimeProvider timeProvider,
        IBlobStorageService blobStorage,
        IPeerIntroductionConsentRepository introConsentRepo,
        IPeerInvitationService invitationService,
        IPeerContactRepository contactRepo,
        IPeerConnectionService peerConnectionService,
        IEventPublisher eventPublisher)
    {
        _chatRepo = chatRepo ?? throw new ArgumentNullException(nameof(chatRepo));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _payloadSender = payloadSender ?? throw new ArgumentNullException(nameof(payloadSender));
        _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _introConsentRepo = introConsentRepo ?? throw new ArgumentNullException(nameof(introConsentRepo));
        _invitationService = invitationService ?? throw new ArgumentNullException(nameof(invitationService));
        _contactRepo = contactRepo ?? throw new ArgumentNullException(nameof(contactRepo));
        _peerConnectionService = peerConnectionService ?? throw new ArgumentNullException(nameof(peerConnectionService));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
    }


    public async ValueTask<DomainResult<PayloadId>> SendMessageAsync(SendMessageCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        bool hasContent = !string.IsNullOrWhiteSpace(command.Content);
        bool hasAttachments = command.Attachments is not null && command.Attachments.Count > 0;
        if (!hasContent && !hasAttachments)
        {
            return DomainResult<PayloadId>.Failure(new DomainError("INVALID_CONTENT", "Message content or attachments must be provided."));
        }

        if (command.Content is not null && command.Content.Length > ChatMessage.MaxContentLength)
        {
            return DomainResult<PayloadId>.Failure(new DomainError("CONTENT_TOO_LONG", $"Message content cannot exceed {ChatMessage.MaxContentLength} characters."));
        }

        var payloadId = PayloadId.New();
        ulong timestampUnixMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();

        ReplyContextDto? cleanReplyContext = null;
        if (command.ReplyContext is not null)
        {
            cleanReplyContext = new ReplyContextDto(
                command.ReplyContext.ParentPayloadId,
                command.ReplyContext.ParentAuthorId);
        }

        IReadOnlyList<MentionDto> sanitizedMentions = MentionHelper.FilterValidSpans(command.Content, command.Mentions);
        IReadOnlyList<MediaAttachmentDto> sanitizedAttachments = SanitizeAttachments(command.Attachments);

        var messageDto = new ChatMessageDto(
            payloadId,
            command.ChannelId,
            timestampUnixMs,
            command.Content ?? string.Empty,
            sanitizedMentions,
            cleanReplyContext,
            command.LinkPreview,
            sanitizedAttachments,
            null);

        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.Message, messageDto);

        uint? activeTimerSeconds = null;
        var directChannel = await _channelRepo.GetDirectByIdAsync(command.ChannelId, ct).ConfigureAwait(false);
        var groupChannel = directChannel?.RelayEndpoint == null
            ? await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct).ConfigureAwait(false)
            : null;
        if (directChannel is null && groupChannel is null)
        {
            return DomainResult<PayloadId>.Failure(new DomainError(DomainErrorCodes.ChannelNotFound, "Target channel was not found."));
        }

        // Pre-outbox guard (mirrors PairwisePayloadSender Phase-1 / OutboundEgressPipeline
        // Phase-3): fail before persisting the transcript row when the channel has no
        // relay anchor, so an unsendable message never lands in the transcript.
        var relayEndpoint = directChannel?.RelayEndpoint ?? groupChannel?.RelayEndpoint;
        var relayIdentityId = directChannel?.RelayIdentityId ?? groupChannel?.RelayIdentityId;
        if (relayEndpoint is null)
        {
            return DomainResult<PayloadId>.Failure(new DomainError("MISSING_RELAY_ENDPOINT", "Channel has no associated RelayEndpoint."));
        }
        if (!relayIdentityId.HasValue)
        {
            return DomainResult<PayloadId>.Failure(new DomainError("MISSING_RELAY_IDENTITY", "Channel has no associated RelayIdentityId."));
        }

        if (directChannel is not null)
        {
            activeTimerSeconds = directChannel.DisappearingMessageTimerSeconds;
            var channelPayload = new ChannelPayload(
                payloadId,
                command.ChannelId,
                command.AuthorId,
                command.RecipientDeviceId,
                envelopeBytes,
                _timeProvider.UtcNow);

            var appendResult = directChannel.AppendPayload(channelPayload, _timeProvider);
            if (appendResult.IsFailure)
            {
                return DomainResult<PayloadId>.Failure(appendResult.Error);
            }

            await _channelRepo.SaveDirectAsync(directChannel, ct).ConfigureAwait(false);
        }
        else
        {
            activeTimerSeconds = groupChannel!.DisappearingMessageTimerSeconds;
            var channelPayload = new ChannelPayload(
                payloadId,
                command.ChannelId,
                command.AuthorId,
                command.RecipientDeviceId,
                envelopeBytes,
                _timeProvider.UtcNow);

            var appendResult = groupChannel.AppendPayload(channelPayload, _timeProvider);
            if (appendResult.IsFailure)
            {
                return DomainResult<PayloadId>.Failure(appendResult.Error);
            }

            await _channelRepo.SaveGroupAsync(groupChannel, ct).ConfigureAwait(false);
        }

        ulong? expiresAtUnixMs = activeTimerSeconds.HasValue
            ? timestampUnixMs + (activeTimerSeconds.Value * 1000UL)
            : null;

        var message = new ChatMessage(
            payloadId,
            command.ChannelId,
            command.AuthorId,
            timestampUnixMs,
            command.Content ?? string.Empty,
            sanitizedMentions,
            cleanReplyContext,
            command.LinkPreview,
            sanitizedAttachments,
            expiresAtUnixMs,
            receivedAtUnixMs: timestampUnixMs);

        await _chatRepo.AddAsync(message, ct).ConfigureAwait(false);

        var outboundContext = new OutboundPayloadContext(
            command.ChannelId,
            command.AuthorId,
            command.RecipientIdentityId,
            command.RecipientDeviceId,
            AppId.Chat,
            envelopeBytes,
            directChannel is not null ? DeliveryRoute.RelayedOneToOne : DeliveryRoute.RelayedGroup);

        var sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
        if (sendResult.IsFailure)
        {
            return DomainResult<PayloadId>.Failure(sendResult.Error);
        }

        // Sidebar snippet/recency refresh (A4): outbound appends must raise the same
        // event inbound appends do — the transcript row was committed above. Sender
        // and owner are both the local author, so notification fanout stays silent.
        await _eventPublisher.PublishAsync(
            new ChannelPayloadAppendedEvent(
                command.ChannelId,
                payloadId,
                _timeProvider.UtcNow,
                command.AuthorId,
                command.AuthorId),
            ct).ConfigureAwait(false);

        return DomainResult<PayloadId>.Success(payloadId);
    }

    public async ValueTask<DomainResult> SetDisappearingTimerAsync(
        ChannelId channelId,
        uint? timerSeconds,
        CancellationToken ct = default)
    {
        var directChannel = await _channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
        if (directChannel is null)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.ChannelNotFound, "Direct channel was not found."));
        }

        var timerResult = directChannel.SetDisappearingMessageTimer(timerSeconds);
        if (timerResult.IsFailure)
        {
            return timerResult;
        }

        await _channelRepo.SaveDirectAsync(directChannel, ct).ConfigureAwait(false);

        // Local timer is persisted — surfaces refresh regardless of whether the
        // outbound ExpirationTimerUpdate payload below reaches the peer.
        await _eventPublisher.PublishAsync(
            new ChannelDisappearingTimerChangedEvent(
                channelId,
                directChannel.DisappearingMessageTimerSeconds,
                _timeProvider.UtcNow,
                directChannel.OwnerIdentityId,
                directChannel.OwnerIdentityId),
            ct).ConfigureAwait(false);

        ulong timestampUnixMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();
        ExpirationTimerLwwState.RecordLocal(directChannel.OwnerIdentityId, channelId, timestampUnixMs);

        var updateDto = new ExpirationTimerUpdateDto(
            channelId,
            directChannel.DisappearingMessageTimerSeconds,
            timestampUnixMs);
        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(
            _serializer,
            ChatPayloadType.ExpirationTimerUpdate,
            updateDto);

        var outboundContext = new OutboundPayloadContext(
            channelId,
            directChannel.OwnerIdentityId,
            directChannel.RemotePeerId,
            default(DeviceId),
            AppId.Chat,
            envelopeBytes,
            DeliveryRoute.RelayedOneToOne);

        return await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
    }

    public async ValueTask<DomainResult> EditMessageAsync(EditMessageCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.NewContent))
        {
            return DomainResult.Failure(new DomainError("INVALID_CONTENT", "Message content cannot be empty."));
        }

        var message = await _chatRepo.GetByIdAsync(command.TargetPayloadId, ct).ConfigureAwait(false);
        if (message is null)
        {
            return DomainResult.Failure(new DomainError("MESSAGE_NOT_FOUND", "Target message could not be found."));
        }

        if (message.ChannelId != command.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target message belongs to a different channel."));
        }

        var validMentions = MentionHelper.FilterValidSpans(command.NewContent, command.NewMentions);
        ulong editedAtUnixMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();
        var editResult = message.ApplyEdit(command.NewContent, validMentions, editedAtUnixMs, command.AuthorId);
        if (editResult.IsFailure)
        {
            return editResult;
        }

        var anchorError = await EnsureRelayAnchorAsync(command.ChannelId, ct).ConfigureAwait(false);
        if (anchorError is not null)
        {
            return anchorError.Value;
        }

        await _chatRepo.UpdateAsync(message, ct).ConfigureAwait(false);

        var editDto = new MessageEditDto(
            command.TargetPayloadId,
            command.ChannelId,
            command.NewContent,
            validMentions,
            editedAtUnixMs);

        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.Edit, editDto);

        var outboundContext = new OutboundPayloadContext(
            command.ChannelId,
            command.AuthorId,
            command.RecipientIdentityId,
            command.RecipientDeviceId,
            AppId.Chat,
            envelopeBytes,
            await ResolveDeliveryRouteAsync(command.ChannelId, command.Route, ct).ConfigureAwait(false));

        var sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
        if (sendResult.IsFailure)
        {
            return sendResult;
        }

        await _eventPublisher.PublishAsync(
            new ChannelPayloadAppendedEvent(
                command.ChannelId,
                command.TargetPayloadId,
                _timeProvider.UtcNow,
                command.AuthorId,
                command.AuthorId),
            ct).ConfigureAwait(false);

        return sendResult;
    }

    public async ValueTask<DomainResult> DeleteMessageAsync(DeleteMessageCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var message = await _chatRepo.GetByIdAsync(command.TargetPayloadId, ct).ConfigureAwait(false);
        if (message is null)
        {
            return DomainResult.Failure(new DomainError("MESSAGE_NOT_FOUND", "Target message could not be found."));
        }

        if (message.ChannelId != command.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target message belongs to a different channel."));
        }

        bool isChannelAdmin = false;
        if (message.AuthorId != command.RequestedBy)
        {
            var groupChannel = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct).ConfigureAwait(false);
            if (groupChannel is not null)
            {
                var member = groupChannel.Members.FirstOrDefault(m => m.Id == command.RequestedBy);
                if (member?.Role == ChannelRole.Admin)
                {
                    isChannelAdmin = true;
                }
            }
        }

        var attachmentsToPurge = message.Attachments;

        ulong deletedAtUnixMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();
        var tombstoneResult = message.ApplyTombstone(command.RequestedBy, deletedAtUnixMs, isChannelAdmin);
        if (tombstoneResult.IsFailure)
        {
            return tombstoneResult;
        }

        var anchorError = await EnsureRelayAnchorAsync(command.ChannelId, ct).ConfigureAwait(false);
        if (anchorError is not null)
        {
            return anchorError.Value;
        }

        await _chatRepo.UpdateAsync(message, ct).ConfigureAwait(false);

        if (attachmentsToPurge.Count > 0)
        {
            foreach (var attachment in attachmentsToPurge)
            {
                if (!string.IsNullOrWhiteSpace(attachment.BlobId.HexDigest))
                {
                    await _blobStorage.DeleteLocalCacheAsync(attachment.BlobId, ct).ConfigureAwait(false);
                }
            }
        }

        var tombstoneDto = new MessageTombstoneDto(
            command.TargetPayloadId,
            command.ChannelId,
            deletedAtUnixMs);

        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.Tombstone, tombstoneDto);

        var outboundContext = new OutboundPayloadContext(
            command.ChannelId,
            command.RequestedBy,
            command.RecipientIdentityId,
            command.RecipientDeviceId,
            AppId.Chat,
            envelopeBytes,
            await ResolveDeliveryRouteAsync(command.ChannelId, command.Route, ct).ConfigureAwait(false));

        var sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
        if (sendResult.IsFailure)
        {
            return sendResult;
        }

        await _eventPublisher.PublishAsync(
            new ChannelPayloadAppendedEvent(
                command.ChannelId,
                command.TargetPayloadId,
                _timeProvider.UtcNow,
                command.RequestedBy,
                command.RequestedBy),
            ct).ConfigureAwait(false);

        return sendResult;
    }

    public async ValueTask<DomainResult> AddReactionAsync(AddReactionCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var message = await _chatRepo.GetByIdAsync(command.TargetPayloadId, ct).ConfigureAwait(false);
        if (message is null)
        {
            return DomainResult.Failure(new DomainError("MESSAGE_NOT_FOUND", "Target message could not be found."));
        }

        if (message.ChannelId != command.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target message belongs to a different channel."));
        }

        ulong nowMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();
        message.AddReaction(command.AuthorId, command.Emoji, nowMs);
        await _chatRepo.UpdateAsync(message, ct).ConfigureAwait(false);

        var update = new ReactionUpdateDto(
            command.TargetPayloadId,
            command.ChannelId,
            command.Emoji.Value,
            ReactionAction.Add,
            nowMs);

        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.Reaction, update);

        var outboundContext = new OutboundPayloadContext(
            command.ChannelId,
            command.AuthorId,
            command.RecipientIdentityId,
            command.RecipientDeviceId,
            AppId.Chat,
            envelopeBytes,
            await ResolveDeliveryRouteAsync(command.ChannelId, command.Route, ct).ConfigureAwait(false));

        return await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
    }

    public async ValueTask<DomainResult> RemoveReactionAsync(RemoveReactionCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var message = await _chatRepo.GetByIdAsync(command.TargetPayloadId, ct).ConfigureAwait(false);
        if (message is null)
        {
            return DomainResult.Failure(new DomainError("MESSAGE_NOT_FOUND", "Target message could not be found."));
        }

        if (message.ChannelId != command.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target message belongs to a different channel."));
        }

        ulong nowMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();
        message.RemoveReaction(command.AuthorId, command.Emoji);
        await _chatRepo.UpdateAsync(message, ct).ConfigureAwait(false);

        var update = new ReactionUpdateDto(
            command.TargetPayloadId,
            command.ChannelId,
            command.Emoji.Value,
            ReactionAction.Remove,
            nowMs);

        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.Reaction, update);

        var outboundContext = new OutboundPayloadContext(
            command.ChannelId,
            command.AuthorId,
            command.RecipientIdentityId,
            command.RecipientDeviceId,
            AppId.Chat,
            envelopeBytes,
            await ResolveDeliveryRouteAsync(command.ChannelId, command.Route, ct).ConfigureAwait(false));

        return await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
    }

    public async ValueTask<DomainResult> MarkAsReadAsync(MarkAsReadCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ulong nowMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();

        bool markedAny = false;
        var targetMessage = await _chatRepo.GetByIdAsync(command.UpToPayloadId, ct).ConfigureAwait(false);
        if (targetMessage is not null && targetMessage.ChannelId == command.ChannelId)
        {
            if (targetMessage.AuthorId != command.ReaderId && targetMessage.ReadAtUnixMs is null)
            {
                targetMessage.MarkAsRead(nowMs);
                await _chatRepo.UpdateAsync(targetMessage, ct).ConfigureAwait(false);
                markedAny = true;
            }

            var channelMessages = await _chatRepo.GetByChannelIdAsync(command.ChannelId, ct).ConfigureAwait(false);
            foreach (var msg in channelMessages)
            {
                // Bulk-compare on the ordering clock (receive time for inbound rows)
                // rather than the sender-claimed timestamp — a peer whose clock runs
                // ahead must not strand older-received messages unread.
                if (msg.Id != targetMessage.Id &&
                    msg.AuthorId != command.ReaderId &&
                    (msg.OrderingTimestampUnixMs < targetMessage.OrderingTimestampUnixMs ||
                     (msg.OrderingTimestampUnixMs == targetMessage.OrderingTimestampUnixMs &&
                      msg.Id.CompareTo(targetMessage.Id) <= 0)) &&
                    msg.ReadAtUnixMs is null)
                {
                    msg.MarkAsRead(nowMs);
                    await _chatRepo.UpdateAsync(msg, ct).ConfigureAwait(false);
                    markedAny = true;
                }
            }
        }

        if (markedAny)
        {
            // Unread badges / relay unread counts refresh off this event — it must fire
            // even on the local-only path where no wire receipt exists.
            await _eventPublisher.PublishAsync(
                new ChannelMessagesReadEvent(
                    command.ChannelId,
                    command.UpToPayloadId,
                    _timeProvider.UtcNow,
                    command.ReaderId,
                    command.ReaderId),
                ct).ConfigureAwait(false);
        }

        if (command.ReceiptPolicy == ReadReceiptPolicy.LocalOnly)
        {
            // Privacy opt-out: local unread clearing already ran; emit zero receipt traffic.
            return DomainResult.Success();
        }

        var receiptDto = new ReadReceiptDto(
            command.ChannelId,
            command.UpToPayloadId,
            nowMs);

        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.ReadReceipt, receiptDto);

        var outboundContext = new OutboundPayloadContext(
            command.ChannelId,
            command.ReaderId,
            command.RecipientIdentityId,
            command.RecipientDeviceId,
            AppId.Chat,
            envelopeBytes,
            await ResolveDeliveryRouteAsync(command.ChannelId, command.Route, ct).ConfigureAwait(false));

        return await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
    }

    public async ValueTask<DomainResult> ShareProfileCapabilityAsync(
        ShareProfileCapabilityCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ulong timestampUnixMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();

        var sourceType = command.SourceType ?? ProfileSourceType.Relay;
        var sourceEndpoint = command.SourceEndpoint ?? "relay";

        var dto = new ProfileCapabilityDto(
            command.ChannelId,
            command.AuthorId,
            command.ProfileKey.ToArray(),
            command.BlindedLocator.ToArray(),
            command.Revision,
            timestampUnixMs,
            command.AuthorPublicKey?.Span.ToArray(),
            sourceEndpoint,
            sourceType);

        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.ProfileCapability, dto);

        var outboundContext = new OutboundPayloadContext(
            command.ChannelId,
            command.AuthorId,
            command.RecipientIdentityId,
            command.RecipientDeviceId,
            AppId.Chat,
            envelopeBytes,
            command.Route);

        return await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
    }

    public async ValueTask<DomainResult<IntroductionConsentId>> RequestIntroductionConsentAsync(
        RequestIntroductionConsentCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var channel = await _channelRepo.GetDirectByIdAsync(command.ChannelId, ct).ConfigureAwait(false);
        if (channel is null)
        {
            return DomainResult<IntroductionConsentId>.Failure(new DomainError(DomainErrorCodes.ChannelNotFound, $"Direct channel '{command.ChannelId.Value}' could not be found."));
        }

        if (command.CandidatePeerId == channel.OwnerIdentityId || command.CandidatePeerId == channel.RemotePeerId)
        {
            return DomainResult<IntroductionConsentId>.Failure(new DomainError(
                "INVALID_CANDIDATE",
                "Cannot introduce a peer to themselves or an existing channel participant."));
        }

        var remotePeerId = command.RequesterId == channel.OwnerIdentityId
            ? channel.RemotePeerId
            : channel.OwnerIdentityId;


        // Block checks
        var remoteContact = await _contactRepo.GetByPeerIdAsync(command.RequesterId, remotePeerId, ct).ConfigureAwait(false);
        if (remoteContact?.TrustLevel == PeerTrustLevel.Blocked)
        {
            return DomainResult<IntroductionConsentId>.Failure(new DomainError("CONTACT_BLOCKED", $"Target contact '{remotePeerId}' is blocked."));
        }

        var candidateContact = await _contactRepo.GetByPeerIdAsync(command.RequesterId, command.CandidatePeerId, ct).ConfigureAwait(false);
        if (candidateContact?.TrustLevel == PeerTrustLevel.Blocked)
        {
            return DomainResult<IntroductionConsentId>.Failure(new DomainError("CANDIDATE_BLOCKED", $"Candidate contact '{command.CandidatePeerId}' is blocked."));
        }

        var requestId = IntroductionConsentId.New();
        ulong nowMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();

        var dto = new IntroductionConsentRequestDto(
            requestId,
            command.CandidatePeerId,
            command.CandidateDisplayName,
            command.Note,
            nowMs);

        var consent = new PeerIntroductionConsent(
            requestId,
            command.ChannelId,
            command.RequesterId,
            remotePeerId,
            command.CandidatePeerId,
            command.CandidateDisplayName,
            command.Note,
            IntroductionDirection.OutboundRequest,
            IntroductionStatus.Pending,
            _timeProvider.UtcNow,
            command.ForwardChannelId);

        await _introConsentRepo.AddAsync(consent, ct).ConfigureAwait(false);

        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.IntroductionConsentRequest, dto);
        var outboundContext = new OutboundPayloadContext(
            command.ChannelId,
            command.RequesterId,
            remotePeerId,
            default(DeviceId),
            AppId.Chat,
            envelopeBytes,
            DeliveryRoute.RelayedOneToOne);

        var sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
        if (sendResult.IsFailure)
        {
            return DomainResult<IntroductionConsentId>.Failure(sendResult.Error);
        }

        return DomainResult<IntroductionConsentId>.Success(requestId);
    }

    public async ValueTask<DomainResult> RespondToIntroductionConsentAsync(
        RespondToIntroductionConsentCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var consent = await _introConsentRepo.GetByIdAsync(command.RequestId, ct).ConfigureAwait(false);
        if (consent is null)
        {
            return DomainResult.Failure(new DomainError("CONSENT_NOT_FOUND", $"Introduction consent request '{command.RequestId}' not found."));
        }

        if (consent.Direction != IntroductionDirection.InboundRequest || consent.Status != IntroductionStatus.Pending)
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_STATE",
                $"Introduction consent '{command.RequestId}' is in status '{consent.Status}' and direction '{consent.Direction}'."));
        }

        var channel = await _channelRepo.GetDirectByIdAsync(consent.ChannelId, ct).ConfigureAwait(false);
        if (channel is null)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.ChannelNotFound, $"Channel '{consent.ChannelId.Value}' not found."));
        }

        ulong nowMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();

        if (command.Allowed)
        {
            if (channel.RelayEndpoint is null)
            {
                return DomainResult.Failure(new DomainError("MISSING_RELAY_ENDPOINT", "Direct channel has no configured RelayEndpoint."));
            }

            var invitationResult = await _invitationService.CreatePeerInvitationAsync(
                consent.LocalIdentityId,
                channel.RelayEndpoint,
                ct).ConfigureAwait(false);


            if (invitationResult.IsFailure)
            {
                return DomainResult.Failure(invitationResult.Error);
            }

            var invitation = invitationResult.Value;
            var allowResult = consent.Allow(invitation, _timeProvider.UtcNow);
            if (allowResult.IsFailure)
            {
                return allowResult;
            }

            await _introConsentRepo.UpdateAsync(consent, ct).ConfigureAwait(false);

            var responseDto = new IntroductionConsentResponseDto(
                command.RequestId,
                Allowed: true,
                PeerInvitationWireDto.FromDomain(invitation),
                DeclineReason: null,
                nowMs);

            var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.IntroductionConsentResponse, responseDto);
            var outboundContext = new OutboundPayloadContext(
                consent.ChannelId,
                consent.LocalIdentityId,
                consent.RemotePeerId,
                default(DeviceId),
                AppId.Chat,
                envelopeBytes,
                DeliveryRoute.RelayedOneToOne);

            return await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
        }
        else
        {
            var declineResult = consent.Decline(command.DeclineReason, _timeProvider.UtcNow);
            if (declineResult.IsFailure)
            {
                return declineResult;
            }

            await _introConsentRepo.UpdateAsync(consent, ct).ConfigureAwait(false);

            var responseDto = new IntroductionConsentResponseDto(
                command.RequestId,
                Allowed: false,
                Invitation: null,
                DeclineReason: command.DeclineReason,
                nowMs);

            var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.IntroductionConsentResponse, responseDto);
            var outboundContext = new OutboundPayloadContext(
                consent.ChannelId,
                consent.LocalIdentityId,
                consent.RemotePeerId,
                default(DeviceId),
                AppId.Chat,
                envelopeBytes,
                DeliveryRoute.RelayedOneToOne);

            return await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
        }
    }

    public async ValueTask<DomainResult> ForwardIntroductionCardAsync(
        ForwardIntroductionCardCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var consent = await _introConsentRepo.GetByIdAsync(command.RequestId, ct).ConfigureAwait(false);
        if (consent is null)
        {
            return DomainResult.Failure(new DomainError("CONSENT_NOT_FOUND", $"Introduction consent '{command.RequestId}' not found."));
        }

        if (consent.Status != IntroductionStatus.Allowed || consent.Invitation is null)
        {
            return DomainResult.Failure(new DomainError("INVALID_STATE", $"Introduction consent '{command.RequestId}' is not in Allowed status or lacks an invitation."));
        }

        var forwardChannel = await _channelRepo.GetDirectByIdAsync(command.ForwardChannelId, ct).ConfigureAwait(false);
        if (forwardChannel is null)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.ChannelNotFound, $"Forward destination channel '{command.ForwardChannelId.Value}' not found."));
        }

        // Same-Exchange scoping / matching check
        if (forwardChannel.RelayEndpoint is null || consent.Invitation.RelayEndpoint != forwardChannel.RelayEndpoint)
        {
            return DomainResult.Failure(new DomainError(
                "EXCHANGE_MISMATCH",
                $"Forwarded invitation RelayEndpoint '{consent.Invitation.RelayEndpoint.Value}' does not match destination channel RelayEndpoint '{forwardChannel.RelayEndpoint?.Value}'."));
        }


        var destinationPeerId = consent.LocalIdentityId == forwardChannel.OwnerIdentityId
            ? forwardChannel.RemotePeerId
            : forwardChannel.OwnerIdentityId;


        ulong nowMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();

        var introducedContact = await _contactRepo.GetByPeerIdAsync(consent.LocalIdentityId, consent.RemotePeerId, ct).ConfigureAwait(false);
        var displayName = !string.IsNullOrWhiteSpace(introducedContact?.Nickname.Value) &&
                          introducedContact.Nickname.Value != consent.RemotePeerId.ToString()
            ? introducedContact.Nickname.Value
            : consent.CandidateDisplayName;

        var cardDto = new PeerIntroductionCardDto(
            command.RequestId,
            consent.RemotePeerId,
            displayName,
            PeerInvitationWireDto.FromDomain(consent.Invitation),
            command.Note ?? consent.Note,
            nowMs);

        var forwardResult = consent.MarkForwarded();
        if (forwardResult.IsFailure)
        {
            return forwardResult;
        }

        await _introConsentRepo.UpdateAsync(consent, ct).ConfigureAwait(false);

        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.PeerIntroductionCard, cardDto);
        var outboundContext = new OutboundPayloadContext(
            command.ForwardChannelId,
            consent.LocalIdentityId,
            destinationPeerId,
            default(DeviceId),
            AppId.Chat,
            envelopeBytes,
            DeliveryRoute.RelayedOneToOne);

        return await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
    }

    public async ValueTask<DomainResult> AcceptPeerIntroductionCardAsync(
        AcceptPeerIntroductionCardCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var consent = await _introConsentRepo.GetByIdAsync(command.RequestId, ct).ConfigureAwait(false);
        if (consent is null)
        {
            return DomainResult.Failure(new DomainError("CONSENT_NOT_FOUND", $"Introduction card '{command.RequestId}' not found."));
        }

        if (consent.Direction != IntroductionDirection.InboundCard)
        {
            return DomainResult.Failure(new DomainError("INVALID_DIRECTION", "Only received introduction cards can be accepted."));
        }

        if (consent.Invitation is null)
        {
            return DomainResult.Failure(new DomainError("MISSING_INVITATION", "Introduction card has no invitation material."));
        }

        // Block & Pinned Key Change Check (SYS-KEY-CHANGE-TRUST-HALT)
        var existingContact = await _contactRepo.GetByPeerIdAsync(command.LocalIdentityId, consent.Invitation.InviterIdentityId, ct).ConfigureAwait(false);
        if (existingContact != null)
        {
            if (existingContact.TrustLevel == PeerTrustLevel.Blocked)
            {
                return DomainResult.Failure(new DomainError("CONTACT_BLOCKED", $"Peer '{consent.Invitation.InviterIdentityId}' is blocked."));
            }

            if (existingContact.PrimaryPublicKey != null &&
                !CryptographicOperations.FixedTimeEquals(existingContact.PrimaryPublicKey.Span, consent.Invitation.InviterIdentityKey.Span))
            {
                return DomainResult.Failure(new DomainError(
                    "IDENTITY_KEY_CHANGED",
                    $"Peer '{consent.Invitation.InviterIdentityId}' IdentityKey does not match previously pinned key."));
            }
        }

        var connectResult = await _peerConnectionService.ConnectWithInvitationAsync(
            command.LocalIdentityId,
            consent.Invitation,
            ct).ConfigureAwait(false);

        if (connectResult.IsFailure)
        {
            return DomainResult.Failure(connectResult.Error);
        }

        var markResult = consent.MarkConnected();
        if (markResult.IsFailure)
        {
            return markResult;
        }

        await _introConsentRepo.UpdateAsync(consent, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    /// <summary>
    /// Resolves the wire route from the persisted channel type rather than trusting the
    /// caller's command — callers historically hardcode <see cref="DeliveryRoute.RelayedOneToOne"/>
    /// even for group sends, which only worked because the egress pipeline branches on
    /// <see cref="OutboundPayloadContext.RecipientIdentityId"/> instead.
    /// </summary>
    // Pre-outbox relay-anchor validation (DEC-OUTBOX-FIRST): mirrors
    // PairwisePayloadSender Phase-1 — direct channel endpoint first, group endpoint
    // fallback — so a mutation never persists when delivery deterministically fails.
    private async ValueTask<DomainResult?> EnsureRelayAnchorAsync(ChannelId channelId, CancellationToken ct)
    {
        var directChannel = await _channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
        var groupChannel = directChannel?.RelayEndpoint == null
            ? await _channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false)
            : null;
        var relayEndpoint = directChannel?.RelayEndpoint ?? groupChannel?.RelayEndpoint;
        var relayIdentityId = directChannel?.RelayIdentityId ?? groupChannel?.RelayIdentityId;
        if (relayEndpoint is null)
        {
            return DomainResult.Failure(new DomainError("MISSING_RELAY_ENDPOINT", "Channel has no associated RelayEndpoint."));
        }
        if (!relayIdentityId.HasValue)
        {
            return DomainResult.Failure(new DomainError("MISSING_RELAY_IDENTITY", "Channel has no associated RelayIdentityId."));
        }
        return null;
    }

    private async ValueTask<DeliveryRoute> ResolveDeliveryRouteAsync(
        ChannelId channelId,
        DeliveryRoute requestedRoute,
        CancellationToken ct)
    {
        if (requestedRoute == DeliveryRoute.RelayedGroup)
        {
            return DeliveryRoute.RelayedGroup;
        }

        return await _channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false) is not null
            ? DeliveryRoute.RelayedGroup
            : requestedRoute;
    }

    private static IReadOnlyList<MediaAttachmentDto> SanitizeAttachments(IReadOnlyList<MediaAttachmentDto>? attachments)

    {
        if (attachments is null || attachments.Count == 0)
        {
            return Array.Empty<MediaAttachmentDto>();
        }

        var sanitized = new List<MediaAttachmentDto>(attachments.Count);
        for (int i = 0; i < attachments.Count; i++)
        {
            var a = attachments[i];
            var cleanName = ChatMediaService.SanitizeMediaFileName(a.FileName, a.ContentType);
            sanitized.Add(cleanName == a.FileName ? a : a with { FileName = cleanName });
        }

        return sanitized;
    }
}
