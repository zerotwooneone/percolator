using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;
using Percolator.PluginSdk.Security;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Ingress;

public sealed class ChatPayloadHandler : IAppPayloadHandler
{
    public const ulong DefaultUnknownGroupCacheTtlMs = 24UL * 60 * 60 * 1000; // 24 hours

    public AppId TargetAppId => AppId.Chat;

    private readonly IChatMessageRepository _chatRepo;
    private readonly IChannelRepository _channelRepo;
    private readonly IGroupInvitationRepository _invitationRepo;
    private readonly IPayloadSerializer _serializer;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IPayloadSender _payloadSender;
    private readonly IUnknownGroupMessageCacheRepository _unknownGroupCache;
    private readonly IBlobStorageService _blobStorage;
    private readonly IPeerProfileRepository _peerProfileRepo;
    private readonly IProfileDeliveryClient _profileDeliveryClient;
    private readonly IProfileManager _profileManager;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IPeerMailboxRoutingRepository _peerMailboxRoutingRepo;
    private readonly IEventPublisher _eventPublisher;
    private readonly IPeerIntroductionConsentRepository _introConsentRepo;
    private readonly IPeerContactRepository _contactRepo;
    private readonly IGroupLifecycleService _groupLifecycleService;
    private readonly IRelayDirectory _relayDirectory;
    private readonly Percolator.Application.Groups.PendingGroupMembershipConfirmer _pendingMembershipConfirmer;
    private readonly ILogger<ChatPayloadHandler> _logger;

    public ChatPayloadHandler(
        IChatMessageRepository chatRepo,
        IChannelRepository channelRepo,
        IGroupInvitationRepository invitationRepo,
        IPayloadSerializer serializer,
        IDateTimeProvider timeProvider,
        IPayloadSender payloadSender,
        IUnknownGroupMessageCacheRepository unknownGroupCache,
        IBlobStorageService blobStorage,
        IPeerProfileRepository peerProfileRepo,
        IProfileDeliveryClient profileDeliveryClient,
        IProfileManager profileManager,
        ICryptoEngine cryptoEngine,
        IPeerMailboxRoutingRepository peerMailboxRoutingRepo,
        IEventPublisher eventPublisher,
        IPeerIntroductionConsentRepository introConsentRepo,
        IPeerContactRepository contactRepo,
        IGroupLifecycleService groupLifecycleService,
        IRelayDirectory relayDirectory,
        Percolator.Application.Groups.PendingGroupMembershipConfirmer pendingMembershipConfirmer,
        ILogger<ChatPayloadHandler> logger)
    {
        _chatRepo = chatRepo ?? throw new ArgumentNullException(nameof(chatRepo));
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _invitationRepo = invitationRepo ?? throw new ArgumentNullException(nameof(invitationRepo));
        _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _payloadSender = payloadSender ?? throw new ArgumentNullException(nameof(payloadSender));
        _unknownGroupCache = unknownGroupCache ?? throw new ArgumentNullException(nameof(unknownGroupCache));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _peerProfileRepo = peerProfileRepo ?? throw new ArgumentNullException(nameof(peerProfileRepo));
        _profileDeliveryClient = profileDeliveryClient ?? throw new ArgumentNullException(nameof(profileDeliveryClient));
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _peerMailboxRoutingRepo = peerMailboxRoutingRepo ?? throw new ArgumentNullException(nameof(peerMailboxRoutingRepo));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _introConsentRepo = introConsentRepo ?? throw new ArgumentNullException(nameof(introConsentRepo));
        _contactRepo = contactRepo ?? throw new ArgumentNullException(nameof(contactRepo));
        _groupLifecycleService = groupLifecycleService ?? throw new ArgumentNullException(nameof(groupLifecycleService));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _pendingMembershipConfirmer = pendingMembershipConfirmer ?? throw new ArgumentNullException(nameof(pendingMembershipConfirmer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }


    public async ValueTask<DomainResult> HandleInboundAsync(InboundPayloadContext context, CancellationToken ct = default)
    {
        if (context.AppId != TargetAppId)
        {
            return DomainResult.Failure(new DomainError("APP_ID_MISMATCH", $"Payload has AppId '{context.AppId}' but handler expects '{TargetAppId}'."));
        }

        var envelopeResult = _serializer.Deserialize<ChatPayloadEnvelopeDto>(context.Payload);
        if (envelopeResult.IsFailure)
        {
            return DomainResult.Failure(new DomainError("DESERIALIZATION_FAILED", envelopeResult.Error.Description));
        }

        var envelope = envelopeResult.Value;

        return envelope.Type switch
        {
            ChatPayloadType.Message => await HandleMessageAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.Edit => await HandleEditAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.Tombstone => await HandleTombstoneAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.Reaction => await HandleReactionAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.ReadReceipt => await HandleReadReceiptAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.GroupInvitation => await HandleGroupInvitationAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.GroupInvitationResponse => await HandleGroupInvitationResponseAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.SystemNotice => await HandleSystemNoticeAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.ProfileCapability => await HandleProfileCapabilityAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.DeliveryReceipt => await HandleDeliveryReceiptAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.IntroductionConsentRequest => await HandleIntroductionConsentRequestAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.IntroductionConsentResponse => await HandleIntroductionConsentResponseAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.PeerIntroductionCard => await HandlePeerIntroductionCardAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.GroupChange => await HandleGroupChangeAsync(envelope.Data, context, ct).ConfigureAwait(false),
            ChatPayloadType.ExpirationTimerUpdate => await HandleExpirationTimerUpdateAsync(envelope.Data, context, ct).ConfigureAwait(false),
            _ => DomainResult.Success() // Forward compatibility: ignore unknown types

        };
    }

    private async Task<RelayEndpoint?> GetChannelRelayEndpointAsync(ChannelId channelId, CancellationToken ct)
    {
        var directChannel = await _channelRepo.GetDirectByIdAsync(channelId, ct).ConfigureAwait(false);
        if (directChannel?.RelayEndpoint is not null)
        {
            return directChannel.RelayEndpoint;
        }

        var groupChannel = await _channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
        return groupChannel?.RelayEndpoint;
    }

    private async Task<EndpointValidationResult> ValidatePeerEndpointAsync(
        string rawUri,
        RelayEndpoint? channelRelayEndpoint,
        PublicIdentityId localOwnerId,
        CancellationToken ct)
    {
        IReadOnlyList<RelayEndpoint> linkedRelays = Array.Empty<RelayEndpoint>();
        try
        {
            var relayEntries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
            linkedRelays = relayEntries
                .Where(entry => entry.LinkedOwnerIdentityIds.Contains(localOwnerId))
                .Select(entry => entry.Endpoint)
                .ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail closed for non-channel endpoints: without the relay directory, only an
            // exact channel-relay match remains trusted and all other endpoints require consent.
            _logger.LogWarning(ex, "Linked relay directory unavailable while validating a peer-supplied endpoint.");
        }

        return TrustedEndpointValidator.Validate(rawUri, channelRelayEndpoint, linkedRelays);
    }

    private async ValueTask<DomainResult> HandleProfileCapabilityAsync(
        ReadOnlyMemory<byte> data,
        InboundPayloadContext context,
        CancellationToken ct)
    {
        var result = _serializer.Deserialize<ProfileCapabilityDto>(data);
        if (result.IsFailure)
        {
            return DomainResult.Failure(result.Error);
        }

        var dto = result.Value;
        var sourceEndpoint = string.IsNullOrWhiteSpace(dto.SourceEndpoint)
            ? null
            : dto.SourceEndpoint.Trim();
        var hasRemoteProfileEndpoint = sourceEndpoint is not null &&
            !string.Equals(sourceEndpoint, "relay", StringComparison.Ordinal);

        // Only relays linked by the receiving persona are candidates — an unfiltered directory
        // listing would let one vault persona match another persona's relay (cross-persona leak).
        var ownerLinkedRelays = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .Where(e => e.LinkedOwnerIdentityIds.Contains(context.RecipientIdentityId))
            .ToArray();

        var sourceEndpointValidation = EndpointValidationResult.AllowedTrusted;
        if (hasRemoteProfileEndpoint)
        {
            var channelRelayEndpoint = await GetChannelRelayEndpointAsync(context.ChannelId, ct).ConfigureAwait(false);
            sourceEndpointValidation = await ValidatePeerEndpointAsync(
                sourceEndpoint!,
                channelRelayEndpoint,
                context.RecipientIdentityId,
                ct).ConfigureAwait(false);
            if (sourceEndpointValidation == EndpointValidationResult.BlockedSsrf)
            {
                _logger.LogWarning(
                    "Dropped inbound profile capability for channel {ChannelId}: peer-supplied source endpoint is blocked by SSRF policy.",
                    context.ChannelId);
                return DomainResult.Success();
            }
        }

        if (context.ChannelId != default && dto.ChannelId != context.ChannelId)
        {
            var matchesScoped = false;
            if (sourceEndpoint is not null)
            {
                var epResult = RelayEndpoint.Create(sourceEndpoint);
                if (epResult.IsSuccess)
                {
                    var relayIdentityId = ownerLinkedRelays
                        .FirstOrDefault(entry => EndpointMatches(entry, epResult.Value))
                        ?.RelayIdentityId;
                    if (relayIdentityId.HasValue)
                    {
                        var expectedScoped = ChannelId.DeterministicForDirect(context.RecipientIdentityId, context.SenderIdentityId, relayIdentityId.Value);
                        if (dto.ChannelId == expectedScoped)
                        {
                            matchesScoped = true;
                        }
                    }
                }
            }

            if (!matchesScoped)
            {
                return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target profile capability belongs to a different channel."));
            }
        }

        using var profileKey = ProfileKey.FromBytes(dto.ProfileKeyBytes);

        // 1. Sealed Sender Delivery Token Derivation & Storage (must occur unconditionally before remote fetch)
        IdentityKey? authorPublicKey = null;
        if (dto.AuthorPublicKeyBytes is not null && dto.AuthorPublicKeyBytes.Length == 32)
        {
            authorPublicKey = IdentityKey.FromSpan(dto.AuthorPublicKeyBytes);
        }

        if (authorPublicKey is not null && sourceEndpoint is not null)
        {
            var endpointResult = RelayEndpoint.Create(sourceEndpoint);
            if (endpointResult.IsSuccess)
            {
                var relayEndpoint = endpointResult.Value;

                var deliveryToken = (dto.DeliveryTokenBytes != null && dto.DeliveryTokenBytes.Length == 16)
                    ? DeliveryToken.FromBytes(dto.DeliveryTokenBytes)
                    : DeliveryToken.DeriveFromProfileKey(profileKey);

                var targetChannelId = (dto.ChannelId != default && dto.ChannelId != context.ChannelId)
                    ? dto.ChannelId
                    : context.ChannelId;

                // Aggregate forgery removed (SIM-008): ingress never fabricates a DirectChannel.
                // Only pre-existing channels are updated with fresh relay endpoints; capabilities
                // for unknown channels are still processed for routing/profile purposes below.
                var directChannel = await _channelRepo.GetDirectByIdAsync(targetChannelId, ct).ConfigureAwait(false);

                // RelayIdentityId is authoritative: the channel's recorded relay id wins, and the
                // endpoint host/port match only consults relays linked by the receiving persona.
                PublicIdentityId? capabilityRelayIdentityId = null;
                if (directChannel?.RelayIdentityId is { } channelRelayId
                    && ownerLinkedRelays.Any(r => r.RelayIdentityId == channelRelayId))
                {
                    capabilityRelayIdentityId = channelRelayId;
                }
                else
                {
                    capabilityRelayIdentityId = ownerLinkedRelays
                        .FirstOrDefault(entry => EndpointMatches(entry, relayEndpoint))
                        ?.RelayIdentityId;
                }

                if (capabilityRelayIdentityId.HasValue)
                {
                    var capability = new PeerMailboxRoutingCapability(
                        context.RecipientIdentityId,
                        context.SenderIdentityId,
                        capabilityRelayIdentityId.Value,
                        deliveryToken,
                        relayEndpoint,
                        _timeProvider.UtcNow);
                    await _peerMailboxRoutingRepo.SaveAsync(capability, ct).ConfigureAwait(false);
                }
                else
                {
                    _logger.LogWarning(
                        "Skipped mailbox routing capability for channel {ChannelId}: no linked relay matches endpoint {Endpoint}.",
                        context.ChannelId, relayEndpoint.Value);
                }

                // Peer-supplied endpoint persisted to channel state only when it matched a
                // persona-linked relay (SYS-UNTRUSTED-ENDPOINT-CONSENT): an unmatched
                // endpoint must never become the channel's anchor — it would be dialed
                // unguarded later and re-classify the attacker's host as AllowedTrusted.
                if (directChannel != null && capabilityRelayIdentityId.HasValue)
                {
                    if (directChannel.RelayEndpoint != relayEndpoint)
                    {
                        directChannel.UpdateRelayEndpoint(relayEndpoint, _timeProvider);
                    }
                    if (directChannel.Status != DirectChannelStatus.Active)
                    {
                        directChannel.Activate(_timeProvider, relayEndpoint, capabilityRelayIdentityId);
                    }
                    await _channelRepo.SaveDirectAsync(directChannel, ct).ConfigureAwait(false);
                }
                else if (directChannel != null)
                {
                    _logger.LogWarning(
                        "Kept existing relay anchor for channel {ChannelId}: peer-supplied endpoint {Endpoint} matches no linked relay.",
                        context.ChannelId, relayEndpoint.Value);
                }
            }
        }

        if (!hasRemoteProfileEndpoint)
        {
            // Null, empty, and the legacy "relay" sentinel carry no remote profile endpoint.
            // Routing-capability handling above remains applicable, but there is no remote
            // profile location to fetch or record as a source snapshot.
            return DomainResult.Success();
        }

        if (sourceEndpointValidation == EndpointValidationResult.RequiresUserConsent)
        {
            _logger.LogWarning(
                "Skipped automatic profile fetch for channel {ChannelId}: peer-supplied source endpoint requires user consent.",
                context.ChannelId);
            return DomainResult.Success();
        }

        // 2. Resolve fetch endpoint URI
        Uri? fetchEndpointUri = null;
        if (sourceEndpoint is not null)
        {
            if (Uri.TryCreate(sourceEndpoint, UriKind.Absolute, out var parsedUri) &&
                (parsedUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                 parsedUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                 parsedUri.Scheme.Equals("percolator", StringComparison.OrdinalIgnoreCase)))
            {
                fetchEndpointUri = parsedUri;
            }
        }

        // 3. Conditional Fetch: check if cached profile is up-to-date
        var cached = await _peerProfileRepo.GetByPeerIdAsync(context.RecipientIdentityId, context.SenderIdentityId, ct).ConfigureAwait(false);
        if (cached is not null && cached.Revision >= dto.Revision)
        {
            return DomainResult.Success();
        }

        // 4. Fetch and decrypt profile package via delivery client, profile manager, and crypto engine
        var locator = BlindedProfileLocator.FromBytes(dto.BlindedLocatorBytes);
        var fetchResult = await _profileDeliveryClient.FetchProfileAsync(fetchEndpointUri, locator, ct).ConfigureAwait(false);
        if (fetchResult.IsFailure)
        {
            // Non-fatal: if the remote peer's profile is not yet hosted or temporarily unavailable,
            // the handshake and channel capability reception must proceed cleanly without rejecting the envelope.
            _logger.LogWarning(
                "Profile fetch failed for peer {PeerId} (locator on {Endpoint}): {ErrorCode} - {ErrorDescription}. Continuing without profile record.",
                context.SenderIdentityId,
                fetchEndpointUri?.ToString() ?? "(none)",
                fetchResult.Error.Code,
                fetchResult.Error.Description);
            return DomainResult.Success();
        }

        var minRevision = Math.Max(cached?.Revision ?? 0u, dto.Revision);
        var hostedRevision = fetchResult.Value.HostedRevision;
        if (hostedRevision < minRevision)
        {
            _logger.LogWarning(
                "Rejected profile rollback for {PeerId}: hosted revision {HostedRevision} < minimum expected {MinRevision}.",
                context.SenderIdentityId,
                hostedRevision,
                minRevision);
            return DomainResult.Success();
        }

        var decryptResult = _profileManager.DecryptProfile(fetchResult.Value.Package, profileKey, _cryptoEngine, hostedRevision);
        if (decryptResult.IsFailure)
        {
            return DomainResult.Failure(decryptResult.Error);
        }

        var decrypted = decryptResult.Value;
        if (decrypted.Revision != hostedRevision)
        {
            return DomainResult.Failure(new DomainError(
                "PROFILE_REVISION_MISMATCH",
                $"Decrypted profile revision {decrypted.Revision} does not match hosted revision {hostedRevision}."));
        }

        var record = new PeerProfileRecord(
            context.RecipientIdentityId,
            context.SenderIdentityId,
            decrypted.DisplayName,
            decrypted.StatusBio,
            decrypted.AvatarReference,
            hostedRevision,
            _timeProvider.UtcNow);

        await _peerProfileRepo.SaveAsync(record, ct).ConfigureAwait(false);

        if (decrypted.AvatarReference is { } avatarRef)
        {
            if (string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri))
            {
                _logger.LogWarning(
                    "Skipped avatar download for channel {ChannelId}: avatar RelayEndpointUri was empty.",
                    context.ChannelId);
            }
            else
            {
                var channelRelayEndpoint = await GetChannelRelayEndpointAsync(context.ChannelId, ct).ConfigureAwait(false);
                var avatarValidation = await ValidatePeerEndpointAsync(
                    avatarRef.RelayEndpointUri, channelRelayEndpoint, context.RecipientIdentityId, ct).ConfigureAwait(false);

                if (avatarValidation != EndpointValidationResult.AllowedTrusted)
                {
                    _logger.LogWarning(
                        "Skipped avatar download for channel {ChannelId}: avatar RelayEndpointUri {Endpoint} is not trusted.",
                        context.ChannelId, avatarRef.RelayEndpointUri);
                }
                else
                {
                    try
                    {
                        await _blobStorage.DownloadBlobAsync(new BlobDownloadRequest(avatarRef), ct: ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Non-fatal: avatar blob fetch failure must not reject valid profile capability ingestion
                        _logger.LogWarning(ex, "Avatar blob download failed for channel {ChannelId}; profile capability ingested without avatar.", context.ChannelId);
                    }
                }
            }
        }

        await _eventPublisher.PublishAsync(
            new Percolator.Application.Profiles.Events.PeerProfileUpdatedApplicationEvent(
                context.RecipientIdentityId, context.SenderIdentityId, record.Revision, _timeProvider.UtcNow),
            ct).ConfigureAwait(false);

        // Record multi-source snapshot without remote-provided expiry heuristics
        var snapshot = new PeerProfileSourceSnapshot(
            context.RecipientIdentityId,
            context.SenderIdentityId,
            sourceEndpoint ?? "relay",
            dto.SourceType,
            decrypted,
            locator,
            _timeProvider.UtcNow);

        await _peerProfileRepo.SaveSourceSnapshotAsync(snapshot, ct: ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    private async Task<IReadOnlyList<MediaAttachmentDto>> StripBlockedAttachmentReferencesAsync(
        IReadOnlyList<MediaAttachmentDto>? attachments,
        RelayEndpoint? channelRelayEndpoint,
        PublicIdentityId localOwnerId,
        CancellationToken ct)
    {
        if (attachments is null || attachments.Count == 0)
        {
            return attachments ?? Array.Empty<MediaAttachmentDto>();
        }

        var sanitized = new List<MediaAttachmentDto>(attachments.Count);
        for (var index = 0; index < attachments.Count; index++)
        {
            var attachment = attachments[index];

            // Inbound filename sanitization (defense in depth — outbound already strips
            // media names): traversal segments, control chars, reserved device names,
            // and trailing dots/spaces collapse to null so the UI falls back to a
            // generated display/save name.
            var sanitizedName = ChatMediaService.SanitizeMediaFileName(attachment.FileName, attachment.ContentType);
            if (!string.Equals(sanitizedName, attachment.FileName, StringComparison.Ordinal))
            {
                attachment = attachment with { FileName = sanitizedName };
            }

            var endpointUri = attachment.OutOfBandReference?.RelayEndpointUri;
            if (string.IsNullOrWhiteSpace(endpointUri))
            {
                sanitized.Add(attachment);
                continue;
            }

            var validation = await ValidatePeerEndpointAsync(
                endpointUri,
                channelRelayEndpoint,
                localOwnerId,
                ct).ConfigureAwait(false);
            if (validation == EndpointValidationResult.BlockedSsrf)
            {
                _logger.LogWarning(
                    "Stripped blocked out-of-band attachment reference at index {AttachmentIndex} from inbound chat message.",
                    index);
                // Omit the invalid attachment itself while preserving the message and all
                // remaining valid attachments.
                continue;
            }

            // AllowedTrusted and RequiresUserConsent both retain the reference. Inbound message
            // ingestion never auto-fetches attachment blobs, so consent-required references remain inert.
            sanitized.Add(attachment);
        }

        return sanitized;
    }

    private async ValueTask<DomainResult> HandleMessageAsync(ReadOnlyMemory<byte> data, InboundPayloadContext context, CancellationToken ct)
    {
        var msgResult = _serializer.Deserialize<ChatMessageDto>(data);
        if (msgResult.IsFailure)
        {
            return DomainResult.Failure(msgResult.Error);
        }

        var dto = msgResult.Value;

        if (dto.ChannelId != context.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target message belongs to a different channel."));
        }

        var existing = await _chatRepo.GetByIdAsync(dto.Id, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return DomainResult.Success();
        }

        var validMentions = MentionHelper.FilterValidSpans(dto.Content, dto.Mentions);

        uint? activeTimerSeconds = null;
        RelayEndpoint? channelRelayEndpoint = null;
        var directChannel = await _channelRepo.GetDirectByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
        if (directChannel is not null)
        {
            channelRelayEndpoint = directChannel.RelayEndpoint;
            activeTimerSeconds = directChannel.DisappearingMessageTimerSeconds;
            var channelPayload = new ChannelPayload(
                dto.Id,
                context.ChannelId,
                context.SenderIdentityId,
                context.SenderDeviceId,
                context.Payload,
                context.ReceivedAtUtc);

            var appendResult = directChannel.AppendPayload(channelPayload, _timeProvider);
            if (appendResult.IsFailure)
            {
                return appendResult;
            }

            await _channelRepo.SaveDirectAsync(directChannel, ct).ConfigureAwait(false);
        }
        else
        {
            var groupChannel = await _channelRepo.GetGroupByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
            if (groupChannel is not null)
            {
                channelRelayEndpoint = groupChannel.RelayEndpoint;
                activeTimerSeconds = groupChannel.DisappearingMessageTimerSeconds;
                var channelPayload = new ChannelPayload(
                    dto.Id,
                    context.ChannelId,
                    context.SenderIdentityId,
                    context.SenderDeviceId,
                    context.Payload,
                    context.ReceivedAtUtc);

                var appendResult = groupChannel.AppendPayload(channelPayload, _timeProvider);
                if (appendResult.IsFailure && appendResult.Error.Code == DomainErrorCodes.SenderNotMember)
                {
                    // Roster lag: the sender's promotion may be committed on the relay
                    // ledger but not yet synced locally — reconcile once and retry the
                    // append before surfacing the failure upstream.
                    var confirmed = await _pendingMembershipConfirmer.TryConfirmActiveMembershipAsync(
                        context.ChannelId, context.RecipientIdentityId, context.SenderIdentityId, ct).ConfigureAwait(false);
                    if (confirmed)
                    {
                        groupChannel = await _channelRepo.GetGroupByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
                        if (groupChannel is not null)
                        {
                            appendResult = groupChannel.AppendPayload(channelPayload, _timeProvider);
                        }
                    }
                }

                if (appendResult.IsFailure)
                {
                    return appendResult;
                }

                // groupChannel is non-null here: a null membership-refetch leaves
                // appendResult in its failure state and returns above.
                await _channelRepo.SaveGroupAsync(groupChannel!, ct).ConfigureAwait(false);
            }
            else
            {
                ulong receivedAtMs = (ulong)context.ReceivedAtUtc.ToUnixTimeMilliseconds();
                var unknownRecord = new UnknownGroupMessageRecord(
                    dto.Id,
                    context.ChannelId,
                    context.SenderIdentityId,
                    context.Payload,
                    receivedAtMs,
                    receivedAtMs + DefaultUnknownGroupCacheTtlMs);

                await _unknownGroupCache.AddAsync(unknownRecord, ct).ConfigureAwait(false);
                return DomainResult.Success();
            }
        }

        ulong receiptBaselineMs = (ulong)context.ReceivedAtUtc.ToUnixTimeMilliseconds();
        ulong expirationBaselineMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();
        ulong? expiresAtUnixMs = activeTimerSeconds.HasValue
            ? expirationBaselineMs + (activeTimerSeconds.Value * 1000UL)
            : null;

        var guardedAttachments = await StripBlockedAttachmentReferencesAsync(
            dto.Attachments,
            channelRelayEndpoint,
            context.RecipientIdentityId,
            ct).ConfigureAwait(false);

        var message = new ChatMessage(
            dto.Id,
            dto.ChannelId,
            context.SenderIdentityId,
            dto.TimestampUnixMs,
            dto.Content,
            validMentions,
            dto.ReplyContext,
            dto.LinkPreview,
            guardedAttachments,
            expiresAtUnixMs,
            dto.EditedAtUnixMs,
            receivedAtUnixMs: (ulong)context.ReceivedAtUtc.ToUnixTimeMilliseconds());

        await _chatRepo.AddAsync(message, ct).ConfigureAwait(false);

        // The append event must fire AFTER the message row exists — consumers
        // re-read the transcript on wake and previously raced the store.
        await _eventPublisher.PublishAsync(
            new ChannelPayloadAppendedEvent(
                context.ChannelId,
                dto.Id,
                context.ReceivedAtUtc,
                context.RecipientIdentityId,
                context.SenderIdentityId),
            ct).ConfigureAwait(false);

        if (directChannel is not null)
        {
            var delivererId = directChannel.OwnerIdentityId != context.SenderIdentityId
                ? directChannel.OwnerIdentityId
                : directChannel.RemotePeerId;

            var route = DeliveryRoute.RelayedOneToOne;

            var receiptDto = new DeliveryReceiptDto(
                context.ChannelId,
                dto.Id,
                receiptBaselineMs);

            var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(
                _serializer,
                ChatPayloadType.DeliveryReceipt,
                receiptDto);

            var outboundContext = new OutboundPayloadContext(
                context.ChannelId,
                delivererId,
                context.SenderIdentityId,
                context.SenderDeviceId,
                AppId.Chat,
                envelopeBytes,
                route);

            // Best-effort enqueue: receipt emission failure must not roll back message storage
            try
            {
                await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Best-effort receipt emission must never throw or reject stored message
            }
        }

        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandleExpirationTimerUpdateAsync(
        ReadOnlyMemory<byte> data,
        InboundPayloadContext context,
        CancellationToken ct)
    {
        var updateResult = _serializer.Deserialize<ExpirationTimerUpdateDto>(data);
        if (updateResult.IsFailure)
        {
            return DomainResult.Failure(updateResult.Error);
        }

        var dto = updateResult.Value;
        if (dto.ChannelId != context.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Expiration timer update belongs to a different channel."));
        }

        var directChannel = await _channelRepo.GetDirectByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
        if (directChannel is null)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.ChannelNotFound, "Expiration timer update target is not a known direct channel."));
        }

        if (!DisappearingMessageTimerRules.TryNormalize(dto.TimerSeconds, out _))
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_DISAPPEARING_TIMER",
                $"Disappearing message timer must be null, 0, or in range 1..{DisappearingMessageTimerRules.MaxTimerSeconds} seconds."));
        }

        if (!ExpirationTimerLwwState.TryRecordInbound(directChannel.OwnerIdentityId, context.ChannelId, dto.TimestampUnixMs))
        {
            return DomainResult.Success();
        }

        var timerResult = directChannel.SetDisappearingMessageTimer(dto.TimerSeconds);
        if (timerResult.IsFailure)
        {
            return timerResult;
        }

        await _channelRepo.SaveDirectAsync(directChannel, ct).ConfigureAwait(false);

        // Inspector/header timer surfaces refresh off this event — deliberately not
        // ChannelPayloadAppendedEvent so notification fanout stays silent.
        await _eventPublisher.PublishAsync(
            new ChannelDisappearingTimerChangedEvent(
                context.ChannelId,
                directChannel.DisappearingMessageTimerSeconds,
                context.ReceivedAtUtc,
                context.RecipientIdentityId,
                context.SenderIdentityId),
            ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandleEditAsync(ReadOnlyMemory<byte> data, InboundPayloadContext context, CancellationToken ct)
    {
        var editResult = _serializer.Deserialize<MessageEditDto>(data);
        if (editResult.IsFailure)
        {
            return DomainResult.Failure(editResult.Error);
        }

        var dto = editResult.Value;

        if (dto.ChannelId != context.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target message belongs to a different channel."));
        }

        var message = await _chatRepo.GetByIdAsync(dto.TargetPayloadId, ct).ConfigureAwait(false);
        if (message is null)
        {
            return DomainResult.Failure(new DomainError("MESSAGE_NOT_FOUND", "Target message could not be found."));
        }

        if (message.ChannelId != context.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target message belongs to a different channel."));
        }

        var validMentions = MentionHelper.FilterValidSpans(dto.NewContent, dto.NewMentions);
        ulong receivedAtUnixMs = (ulong)context.ReceivedAtUtc.ToUnixTimeMilliseconds();

        var appliedResult = message.ApplyEdit(
            dto.NewContent,
            validMentions,
            dto.EditedAtUnixMs,
            context.SenderIdentityId,
            receivedAtUnixMs);

        if (appliedResult.IsFailure)
        {
            return appliedResult;
        }

        await _chatRepo.UpdateAsync(message, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandleTombstoneAsync(ReadOnlyMemory<byte> data, InboundPayloadContext context, CancellationToken ct)
    {
        var tombstoneResult = _serializer.Deserialize<MessageTombstoneDto>(data);
        if (tombstoneResult.IsFailure)
        {
            return DomainResult.Failure(tombstoneResult.Error);
        }

        var dto = tombstoneResult.Value;

        if (dto.ChannelId != context.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target message belongs to a different channel."));
        }

        var message = await _chatRepo.GetByIdAsync(dto.TargetPayloadId, ct).ConfigureAwait(false);
        if (message is null)
        {
            return DomainResult.Failure(new DomainError("MESSAGE_NOT_FOUND", "Target message could not be found."));
        }

        if (message.ChannelId != context.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target message belongs to a different channel."));
        }

        var attachmentsToPurge = message.Attachments;
        ulong receivedAtUnixMs = (ulong)context.ReceivedAtUtc.ToUnixTimeMilliseconds();

        if (context.SenderIdentityId == message.AuthorId)
        {
            var tombstoneResultApplied = message.ApplyTombstone(
                context.SenderIdentityId,
                dto.DeletedAtUnixMs,
                isChannelAdmin: false,
                receivedAtUnixMs: receivedAtUnixMs);

            if (tombstoneResultApplied.IsFailure)
            {
                return tombstoneResultApplied;
            }
        }
        else
        {
            var groupChannel = await _channelRepo.GetGroupByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
            var member = groupChannel?.Members.FirstOrDefault(m => m.Id == context.SenderIdentityId);
            if (member?.Role == ChannelRole.Admin)
            {
                var tombstoneResultApplied = message.ApplyTombstone(
                    context.SenderIdentityId,
                    dto.DeletedAtUnixMs,
                    isChannelAdmin: true,
                    receivedAtUnixMs: receivedAtUnixMs);

                if (tombstoneResultApplied.IsFailure)
                {
                    return tombstoneResultApplied;
                }
            }
            else
            {
                return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only the author or a channel administrator can delete this message."));
            }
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

        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandleReactionAsync(ReadOnlyMemory<byte> data, InboundPayloadContext context, CancellationToken ct)
    {
        var reactionResult = _serializer.Deserialize<ReactionUpdateDto>(data);
        if (reactionResult.IsFailure)
        {
            return DomainResult.Failure(reactionResult.Error);
        }

        var dto = reactionResult.Value;

        if (dto.ChannelId != context.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target message belongs to a different channel."));
        }

        var emojiResult = Emoji.Create(dto.Emoji);
        if (emojiResult.IsFailure)
        {
            return DomainResult.Failure(emojiResult.Error);
        }

        var message = await _chatRepo.GetByIdAsync(dto.TargetPayloadId, ct).ConfigureAwait(false);
        if (message is null)
        {
            return DomainResult.Failure(new DomainError("MESSAGE_NOT_FOUND", "Target message could not be found."));
        }

        if (message.ChannelId != context.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Target message belongs to a different channel."));
        }

        if (dto.Action == ReactionAction.Add)
        {
            message.AddReaction(context.SenderIdentityId, emojiResult.Value, dto.TimestampUnixMs);
        }
        else
        {
            message.RemoveReaction(context.SenderIdentityId, emojiResult.Value);
        }

        await _chatRepo.UpdateAsync(message, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandleReadReceiptAsync(ReadOnlyMemory<byte> data, InboundPayloadContext context, CancellationToken ct)
    {
        var receiptResult = _serializer.Deserialize<ReadReceiptDto>(data);
        if (receiptResult.IsFailure)
        {
            return DomainResult.Failure(receiptResult.Error);
        }

        var dto = receiptResult.Value;

        if (dto.ChannelId != context.ChannelId)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Read receipt belongs to a different channel."));
        }

        ulong effectiveReadMs = (ulong)context.ReceivedAtUtc.ToUnixTimeMilliseconds();
        var targetMessage = await _chatRepo.GetByIdAsync(dto.UpToPayloadId, ct).ConfigureAwait(false);
        if (targetMessage is not null && targetMessage.ChannelId == context.ChannelId)
        {
            // Scalar "read by at least one member" semantics: a peer's receipt can only
            // attest to OUR outgoing messages (AuthorId == the local recipient persona).
            // Matching on AuthorId != sender would mis-mark every other member's messages
            // in a group channel.
            if (targetMessage.AuthorId == context.RecipientIdentityId && targetMessage.ReadAtUnixMs is null)
            {
                targetMessage.MarkAsRead(effectiveReadMs);
                await _chatRepo.UpdateAsync(targetMessage, ct).ConfigureAwait(false);
            }

            var channelMessages = await _chatRepo.GetByChannelIdAsync(context.ChannelId, ct).ConfigureAwait(false);
            foreach (var msg in channelMessages)
            {
                if (msg.Id != targetMessage.Id &&
                    msg.AuthorId == context.RecipientIdentityId &&
                    (msg.OrderingTimestampUnixMs < targetMessage.OrderingTimestampUnixMs ||
                     (msg.OrderingTimestampUnixMs == targetMessage.OrderingTimestampUnixMs &&
                      msg.Id.CompareTo(targetMessage.Id) <= 0)) &&
                    msg.ReadAtUnixMs is null)
                {
                    msg.MarkAsRead(effectiveReadMs);
                    await _chatRepo.UpdateAsync(msg, ct).ConfigureAwait(false);
                }
            }

            // Inbound receipt mutated transcript state — publish so UI unread badges /
            // transcript views refresh without waiting for the next local action.
            await _eventPublisher.PublishAsync(new ChannelMessagesReadEvent(
                context.ChannelId,
                dto.UpToPayloadId,
                _timeProvider.UtcNow,
                context.RecipientIdentityId,
                context.SenderIdentityId), ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandleDeliveryReceiptAsync(
        ReadOnlyMemory<byte> data,
        InboundPayloadContext context,
        CancellationToken ct)
    {
        var receiptResult = _serializer.Deserialize<DeliveryReceiptDto>(data);
        if (receiptResult.IsFailure)
        {
            return DomainResult.Failure(receiptResult.Error);
        }

        var dto = receiptResult.Value;

        if (dto.ChannelId != context.ChannelId)
        {
            return DomainResult.Failure(new DomainError(
                "CHANNEL_MISMATCH",
                "Delivery receipt belongs to a different channel."));
        }

        ulong effectiveDeliveredMs = (ulong)context.ReceivedAtUtc.ToUnixTimeMilliseconds();
        var targetMessage = await _chatRepo.GetByIdAsync(dto.UpToPayloadId, ct).ConfigureAwait(false);
        if (targetMessage is not null && targetMessage.ChannelId == context.ChannelId)
        {
            // Same local-owner restriction as read receipts: a peer's delivery receipt
            // marks only OUR outgoing messages delivered, never other members' rows.
            if (targetMessage.AuthorId == context.RecipientIdentityId && targetMessage.DeliveredAtUnixMs is null)
            {
                targetMessage.MarkAsDelivered(effectiveDeliveredMs);
                await _chatRepo.UpdateAsync(targetMessage, ct).ConfigureAwait(false);
            }

            var channelMessages = await _chatRepo.GetByChannelIdAsync(context.ChannelId, ct).ConfigureAwait(false);
            foreach (var msg in channelMessages)
            {
                if (msg.Id != targetMessage.Id &&
                    msg.AuthorId == context.RecipientIdentityId &&
                    (msg.OrderingTimestampUnixMs < targetMessage.OrderingTimestampUnixMs ||
                     (msg.OrderingTimestampUnixMs == targetMessage.OrderingTimestampUnixMs &&
                      msg.Id.CompareTo(targetMessage.Id) <= 0)) &&
                    msg.DeliveredAtUnixMs is null)
                {
                    msg.MarkAsDelivered(effectiveDeliveredMs);
                    await _chatRepo.UpdateAsync(msg, ct).ConfigureAwait(false);
                }
            }

            // Delivery receipts mutate the same transcript state the UI watches —
            // ChannelMessagesReadEvent already drives the transcript/unread refresh.
            await _eventPublisher.PublishAsync(new ChannelMessagesReadEvent(
                context.ChannelId,
                dto.UpToPayloadId,
                _timeProvider.UtcNow,
                context.RecipientIdentityId,
                context.SenderIdentityId), ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandleGroupInvitationAsync(ReadOnlyMemory<byte> data, InboundPayloadContext context, CancellationToken ct)
    {
        var inviteResult = _serializer.Deserialize<GroupInvitationDto>(data);
        if (inviteResult.IsFailure)
        {
            return DomainResult.Failure(inviteResult.Error);
        }

        var dto = inviteResult.Value;

        var invitation = new PendingGroupInvitation(
            context.RecipientIdentityId,
            dto.InvitationId,
            dto.TargetGroupChannelId,
            dto.GroupName,
            context.SenderIdentityId,
            dto.RelayEndpoint,
            dto.ExpiresAtUnixMs,
            initialMembers: dto.Members,
            groupMasterKey: dto.GroupMasterKey,
            zkGroupPublicParams: dto.ZkGroupPublicParams,
            revision: dto.Revision,
            relaySigningPublicKey: dto.RelaySigningPublicKey);

        await _invitationRepo.AddAsync(invitation, ct).ConfigureAwait(false);

        await _eventPublisher.PublishAsync(new GroupInvitationReceivedApplicationEvent(
            context.RecipientIdentityId,
            dto.InvitationId,
            dto.TargetGroupChannelId,
            dto.GroupName,
            context.SenderIdentityId,
            dto.RelayEndpoint,
            dto.Members,
            _timeProvider.UtcNow), ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandleGroupInvitationResponseAsync(ReadOnlyMemory<byte> data, InboundPayloadContext context, CancellationToken ct)
    {
        var responseResult = _serializer.Deserialize<GroupInvitationResponseDto>(data);
        if (responseResult.IsFailure)
        {
            return DomainResult.Failure(responseResult.Error);
        }

        var dto = responseResult.Value;

        var existing = await _invitationRepo.GetByIdAsync(context.RecipientIdentityId, dto.InvitationId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            if (dto.Accepted)
            {
                existing.Accept(dto.RespondedAtUnixMs);
            }
            else
            {
                existing.Decline(dto.RespondedAtUnixMs);
            }

            await _invitationRepo.UpdateAsync(existing, ct).ConfigureAwait(false);
        }

        // Membership orchestration removed (SIM-008): invitation responses are plain notifications.
        // Membership convergence happens exclusively through relay-signed group changes fanned out
        // by the group lifecycle service.
        await _eventPublisher.PublishAsync(new GroupInvitationResponseReceivedApplicationEvent(
            dto.InvitationId,
            dto.TargetGroupChannelId,
            context.SenderIdentityId,
            dto.Accepted,
            _timeProvider.UtcNow), ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandleGroupChangeAsync(ReadOnlyMemory<byte> data, InboundPayloadContext context, CancellationToken ct)
    {
        var changeResult = _serializer.Deserialize<GroupChangeDto>(data);
        if (changeResult.IsFailure)
        {
            return DomainResult.Failure(changeResult.Error);
        }

        var dto = changeResult.Value;
        if (dto.SignedGroupChange is null || dto.SignedGroupChange.Length == 0)
        {
            return DomainResult.Failure(new DomainError("INVALID_PAYLOAD", "Group change payload carries no signed change bytes."));
        }

        // Pure translation: validate, deserialize, dispatch to the lifecycle service.
        return await _groupLifecycleService.ApplyInboundGroupChangeAsync(
            new ApplyInboundGroupChangeCommand(
                dto.ChannelId,
                context.RecipientIdentityId,
                SignedGroupChangeBytes.FromSpan(dto.SignedGroupChange)),
            ct).ConfigureAwait(false);
    }

    private async ValueTask<DomainResult> HandleSystemNoticeAsync(ReadOnlyMemory<byte> data, InboundPayloadContext context, CancellationToken ct)
    {
        var noticeResult = _serializer.Deserialize<SystemNoticeDto>(data);
        if (noticeResult.IsFailure)
        {
            return DomainResult.Failure(noticeResult.Error);
        }

        var dto = noticeResult.Value;
        if (dto.NoticeType == SystemNoticeType.SafetyNumberChanged)
        {
            if (dto.ChannelId != context.ChannelId)
            {
                return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "System notice belongs to a different channel."));
            }

            return DomainResult.Success();
        }

        // Group roster system notices no longer mutate membership (SIM-008): membership
        // convergence happens exclusively through relay-signed group changes. Notices are
        // informational only — they may legitimately arrive over a pairwise direct channel
        // while targeting a group channel, so no channel-match guard applies.
        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandleIntroductionConsentRequestAsync(
        ReadOnlyMemory<byte> data,
        InboundPayloadContext context,
        CancellationToken ct)
    {
        var result = _serializer.Deserialize<IntroductionConsentRequestDto>(data);
        if (result.IsFailure)
        {
            return DomainResult.Failure(result.Error);
        }

        var dto = result.Value;
        var channel = await _channelRepo.GetDirectByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
        if (channel is null)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.ChannelNotFound, "Introduction consent request received on unknown or non-direct channel."));
        }

        // Verify sender is the other channel participant
        if (context.SenderIdentityId != channel.OwnerIdentityId && context.SenderIdentityId != channel.RemotePeerId)
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_SENDER", "Introduction sender is not a channel participant."));
        }


        // Block checks
        var senderContact = await _contactRepo.GetByPeerIdAsync(context.RecipientIdentityId, context.SenderIdentityId, ct).ConfigureAwait(false);
        if (senderContact?.TrustLevel == PeerTrustLevel.Blocked)
        {
            return DomainResult.Failure(new DomainError("CONTACT_BLOCKED", "Sender is blocked."));
        }

        var candidateContact = await _contactRepo.GetByPeerIdAsync(context.RecipientIdentityId, dto.CandidatePeerId, ct).ConfigureAwait(false);
        if (candidateContact?.TrustLevel == PeerTrustLevel.Blocked)
        {
            return DomainResult.Failure(new DomainError("CANDIDATE_BLOCKED", "Candidate peer is blocked."));
        }

        var consent = new PeerIntroductionConsent(
            dto.RequestId,
            context.ChannelId,
            context.RecipientIdentityId,
            context.SenderIdentityId,
            dto.CandidatePeerId,
            dto.CandidateDisplayName,
            dto.Note,
            IntroductionDirection.InboundRequest,
            IntroductionStatus.Pending,
            context.ReceivedAtUtc);

        await _introConsentRepo.AddAsync(consent, ct).ConfigureAwait(false);

        await _eventPublisher.PublishAsync(new IntroductionConsentRequestedApplicationEvent(
            dto.RequestId,
            context.ChannelId,
            context.SenderIdentityId,
            dto.CandidatePeerId,
            dto.CandidateDisplayName,
            dto.Note,
            context.ReceivedAtUtc), ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandleIntroductionConsentResponseAsync(
        ReadOnlyMemory<byte> data,
        InboundPayloadContext context,
        CancellationToken ct)
    {
        var result = _serializer.Deserialize<IntroductionConsentResponseDto>(data);
        if (result.IsFailure)
        {
            return DomainResult.Failure(result.Error);
        }

        var dto = result.Value;
        var consent = await _introConsentRepo.GetByIdAsync(dto.RequestId, ct).ConfigureAwait(false);
        if (consent is null)
        {
            return DomainResult.Failure(new DomainError("CONSENT_NOT_FOUND", $"Matching introduction consent '{dto.RequestId}' not found."));
        }

        if (consent.Direction != IntroductionDirection.OutboundRequest)
        {
            return DomainResult.Failure(new DomainError("INVALID_DIRECTION", "Received introduction consent response for non-outbound request."));
        }

        if (context.SenderIdentityId != consent.RemotePeerId || context.ChannelId != consent.ChannelId)
        {
            return DomainResult.Failure(new DomainError("SENDER_MISMATCH", "Introduction consent responder does not match target contact or channel."));
        }

        if (dto.Allowed && dto.Invitation != null)
        {
            var invitationResult = dto.Invitation.ToDomain();
            if (invitationResult.IsFailure)
            {
                return DomainResult.Failure(invitationResult.Error);
            }

            var invitation = invitationResult.Value;
            var allowResult = consent.Allow(invitation, context.ReceivedAtUtc);
            if (allowResult.IsFailure)
            {
                return allowResult;
            }

            await _introConsentRepo.UpdateAsync(consent, ct).ConfigureAwait(false);

            await _eventPublisher.PublishAsync(new IntroductionConsentResolvedApplicationEvent(
                dto.RequestId,
                context.ChannelId,
                context.SenderIdentityId,
                Allowed: true,
                DeclineReason: null,
                invitation,
                context.ReceivedAtUtc), ct).ConfigureAwait(false);

            // Auto-forward if ForwardChannelId is specified and matching Exchange endpoint
            if (consent.ForwardChannelId.HasValue)
            {
                var forwardChannel = await _channelRepo.GetDirectByIdAsync(consent.ForwardChannelId.Value, ct).ConfigureAwait(false);
                if (forwardChannel != null && invitation.RelayEndpoint == forwardChannel.RelayEndpoint)
                {
                    var destinationPeerId = consent.LocalIdentityId == forwardChannel.OwnerIdentityId
                        ? forwardChannel.RemotePeerId
                        : forwardChannel.OwnerIdentityId;

                    ulong nowMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();

                    var introducedContact = await _contactRepo.GetByPeerIdAsync(consent.LocalIdentityId, consent.RemotePeerId, ct).ConfigureAwait(false);
                    var profile = await _peerProfileRepo.GetByPeerIdAsync(consent.LocalIdentityId, consent.RemotePeerId, ct).ConfigureAwait(false);

                    string displayName = consent.CandidateDisplayName;
                    if (!string.IsNullOrWhiteSpace(introducedContact?.Nickname.Value) &&
                        introducedContact.Nickname.Value != consent.RemotePeerId.ToString())
                    {
                        displayName = introducedContact.Nickname.Value;
                    }
                    else if (!string.IsNullOrWhiteSpace(profile?.DisplayName))
                    {
                        displayName = profile.DisplayName;
                    }

                    var cardDto = new PeerIntroductionCardDto(
                        dto.RequestId,
                        consent.RemotePeerId,
                        displayName,
                        dto.Invitation,
                        consent.Note,
                        nowMs);

                    var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.PeerIntroductionCard, cardDto);
                    var outboundContext = new OutboundPayloadContext(
                        consent.ForwardChannelId.Value,
                        consent.LocalIdentityId,
                        destinationPeerId,
                        default(DeviceId),
                        AppId.Chat,
                        envelopeBytes,
                        DeliveryRoute.RelayedOneToOne);

                    var forwardSendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
                    if (forwardSendResult.IsSuccess)
                    {
                        consent.MarkForwarded();
                        await _introConsentRepo.UpdateAsync(consent, ct).ConfigureAwait(false);
                    }
                }
            }
        }
        else
        {
            var declineResult = consent.Decline(dto.DeclineReason, context.ReceivedAtUtc);
            if (declineResult.IsFailure)
            {
                return declineResult;
            }

            await _introConsentRepo.UpdateAsync(consent, ct).ConfigureAwait(false);

            await _eventPublisher.PublishAsync(new IntroductionConsentResolvedApplicationEvent(
                dto.RequestId,
                context.ChannelId,
                context.SenderIdentityId,
                Allowed: false,
                dto.DeclineReason,
                Invitation: null,
                context.ReceivedAtUtc), ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    private async ValueTask<DomainResult> HandlePeerIntroductionCardAsync(
        ReadOnlyMemory<byte> data,
        InboundPayloadContext context,
        CancellationToken ct)
    {
        var result = _serializer.Deserialize<PeerIntroductionCardDto>(data);
        if (result.IsFailure)
        {
            return DomainResult.Failure(result.Error);
        }

        var dto = result.Value;
        var channel = await _channelRepo.GetDirectByIdAsync(context.ChannelId, ct).ConfigureAwait(false);
        if (channel is null)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.ChannelNotFound, "PeerIntroductionCard received on unknown or non-direct channel."));
        }

        var invitationResult = dto.Invitation.ToDomain();
        if (invitationResult.IsFailure)
        {
            return DomainResult.Failure(invitationResult.Error);
        }

        var invitation = invitationResult.Value;

        // Same-Exchange scoping: ensure invitation RelayEndpoint matches the channel RelayEndpoint
        if (channel.RelayEndpoint is null || invitation.RelayEndpoint != channel.RelayEndpoint)
        {
            return DomainResult.Failure(new DomainError(
                "EXCHANGE_MISMATCH",
                $"PeerIntroductionCard invitation RelayEndpoint '{invitation.RelayEndpoint.Value}' does not match channel RelayEndpoint '{channel.RelayEndpoint?.Value}'."));
        }


        // Block and key-change checks (SYS-KEY-CHANGE-TRUST-HALT)
        var senderContact = await _contactRepo.GetByPeerIdAsync(context.RecipientIdentityId, context.SenderIdentityId, ct).ConfigureAwait(false);
        if (senderContact?.TrustLevel == PeerTrustLevel.Blocked)
        {
            return DomainResult.Failure(new DomainError("CONTACT_BLOCKED", "Sender is blocked."));
        }

        var introducedContact = await _contactRepo.GetByPeerIdAsync(context.RecipientIdentityId, dto.IntroducedPeerId, ct).ConfigureAwait(false);
        if (introducedContact != null)
        {
            if (introducedContact.TrustLevel == PeerTrustLevel.Blocked)
            {
                return DomainResult.Failure(new DomainError("CONTACT_BLOCKED", "Introduced peer is blocked."));
            }

            if (introducedContact.PrimaryPublicKey != null &&
                !CryptographicOperations.FixedTimeEquals(introducedContact.PrimaryPublicKey.Span, invitation.InviterIdentityKey.Span))
            {
                return DomainResult.Failure(new DomainError(
                    "IDENTITY_KEY_CHANGED",
                    $"Introduced peer '{dto.IntroducedPeerId}' IdentityKey does not match previously pinned key."));
            }
        }

        var cardConsent = new PeerIntroductionConsent(
            dto.RequestId,
            context.ChannelId,
            context.RecipientIdentityId,
            context.SenderIdentityId,
            dto.IntroducedPeerId,
            dto.IntroducedDisplayName,
            dto.Note,
            IntroductionDirection.InboundCard,
            IntroductionStatus.Pending,
            context.ReceivedAtUtc,
            invitation: invitation);

        await _introConsentRepo.AddAsync(cardConsent, ct).ConfigureAwait(false);

        await _eventPublisher.PublishAsync(new PeerIntroductionCardReceivedApplicationEvent(
            dto.RequestId,
            context.ChannelId,
            context.SenderIdentityId,
            dto.IntroducedPeerId,
            dto.IntroducedDisplayName,
            invitation,
            dto.Note,
            context.ReceivedAtUtc), ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    private static bool EndpointMatches(RelayDirectoryEntry entry, RelayEndpoint endpoint)
        => string.Equals(entry.Endpoint.Host, endpoint.Host, StringComparison.OrdinalIgnoreCase)
            && entry.Endpoint.Port == endpoint.Port;
}
