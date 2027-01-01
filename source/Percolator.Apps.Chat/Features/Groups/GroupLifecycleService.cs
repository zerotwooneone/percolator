using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Percolator.PluginSdk.Profiles;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Ingress;
using Percolator.Application.Groups;
using Percolator.Application.Ports;
using Percolator.Application.Services;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Groups;

/// <summary>
/// Orchestrates the Group V2 lifecycle: relay-first mutation sequencing with local state
/// persisted only after relay commit succeeds. All ZK key derivation is delegated to the
/// <see cref="IZkGroupCryptoOperations"/> port; zero raw key derivation lives here.
/// </summary>
public sealed class GroupLifecycleService : IGroupLifecycleService
{
    private const int MaxEpochConflictRetries = 3;
    private static readonly TimeSpan InvitationTtl = TimeSpan.FromDays(7);

    private readonly IChannelRepository _channelRepo;
    private readonly IGroupInvitationRepository _invitationRepo;
    private readonly IGroupCredentialsRepository _credentialsRepo;
    private readonly IAnonymousGroupRelayClient _relayClient;
    private readonly IZkGroupCryptoOperations _zkGroupCrypto;
    private readonly IZkProofEngine _proofEngine;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IPayloadSender _payloadSender;
    private readonly IPayloadSerializer _serializer;
    private readonly IGroupKeyDistributionService _keyDistributionService;
    private readonly ILocalIdentityKeyStore _localIdentityKeyStore;
    private readonly IGroupStateSynchronizer _groupStateSynchronizer;
    private readonly IIdentityProfileRepository _identityProfileRepo;
    private readonly IUnknownGroupMessageCacheRepository _unknownGroupCache;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IEventPublisher _eventPublisher;
    private readonly IPeerContactRepository _peerContactRepo;
    private readonly IGroupWireCodec _wireCodec;
    private readonly IAuthCredentialStore _authCredentialStore;
    private readonly IRelayAuthCredentialClient _authCredentialClient;
    private readonly IRelayDirectory _relayDirectory;
    private readonly GroupSendEndorsementCoordinator _endorsementCoordinator;
    private readonly IGroupStatePersistenceUnit _persistenceUnit;
    private readonly IProfileDeliveryClient _profileDeliveryClient;
    private readonly IBlobStorageService _blobStorage;
    private readonly IGroupAvatarReferenceSerializer _avatarReferenceSerializer;
    private readonly IChannelRelayResolver _channelRelayResolver;
    private readonly ILogger<GroupLifecycleService> _logger;

    public GroupLifecycleService(
        IChannelRepository channelRepo,
        IGroupInvitationRepository invitationRepo,
        IGroupCredentialsRepository credentialsRepo,
        IAnonymousGroupRelayClient relayClient,
        IZkGroupCryptoOperations zkGroupCrypto,
        IZkProofEngine proofEngine,
        ICryptoEngine cryptoEngine,
        IPayloadSender payloadSender,
        IPayloadSerializer serializer,
        IGroupKeyDistributionService keyDistributionService,
        ILocalIdentityKeyStore localIdentityKeyStore,
        IGroupStateSynchronizer groupStateSynchronizer,
        IIdentityProfileRepository identityProfileRepo,
        IUnknownGroupMessageCacheRepository unknownGroupCache,
        IDateTimeProvider timeProvider,
        IEventPublisher eventPublisher,
        IPeerContactRepository peerContactRepo,
        IGroupWireCodec wireCodec,
        IAuthCredentialStore authCredentialStore,
        IRelayAuthCredentialClient authCredentialClient,
        IRelayDirectory relayDirectory,
        GroupSendEndorsementCoordinator endorsementCoordinator,
        IGroupStatePersistenceUnit persistenceUnit,
        IProfileDeliveryClient profileDeliveryClient,
        IBlobStorageService blobStorage,
        IGroupAvatarReferenceSerializer avatarReferenceSerializer,
        IChannelRelayResolver channelRelayResolver,
        ILogger<GroupLifecycleService> logger)
    {
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _invitationRepo = invitationRepo ?? throw new ArgumentNullException(nameof(invitationRepo));
        _credentialsRepo = credentialsRepo ?? throw new ArgumentNullException(nameof(credentialsRepo));
        _relayClient = relayClient ?? throw new ArgumentNullException(nameof(relayClient));
        _zkGroupCrypto = zkGroupCrypto ?? throw new ArgumentNullException(nameof(zkGroupCrypto));
        _proofEngine = proofEngine ?? throw new ArgumentNullException(nameof(proofEngine));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _payloadSender = payloadSender ?? throw new ArgumentNullException(nameof(payloadSender));
        _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
        _keyDistributionService = keyDistributionService ?? throw new ArgumentNullException(nameof(keyDistributionService));
        _localIdentityKeyStore = localIdentityKeyStore ?? throw new ArgumentNullException(nameof(localIdentityKeyStore));
        _groupStateSynchronizer = groupStateSynchronizer ?? throw new ArgumentNullException(nameof(groupStateSynchronizer));
        _identityProfileRepo = identityProfileRepo ?? throw new ArgumentNullException(nameof(identityProfileRepo));
        _unknownGroupCache = unknownGroupCache ?? throw new ArgumentNullException(nameof(unknownGroupCache));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _peerContactRepo = peerContactRepo ?? throw new ArgumentNullException(nameof(peerContactRepo));
        _wireCodec = wireCodec ?? throw new ArgumentNullException(nameof(wireCodec));
        _authCredentialStore = authCredentialStore ?? throw new ArgumentNullException(nameof(authCredentialStore));
        _authCredentialClient = authCredentialClient ?? throw new ArgumentNullException(nameof(authCredentialClient));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _endorsementCoordinator = endorsementCoordinator ?? throw new ArgumentNullException(nameof(endorsementCoordinator));
        _persistenceUnit = persistenceUnit ?? throw new ArgumentNullException(nameof(persistenceUnit));
        _profileDeliveryClient = profileDeliveryClient ?? throw new ArgumentNullException(nameof(profileDeliveryClient));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _avatarReferenceSerializer = avatarReferenceSerializer ?? throw new ArgumentNullException(nameof(avatarReferenceSerializer));
        _channelRelayResolver = channelRelayResolver ?? throw new ArgumentNullException(nameof(channelRelayResolver));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask<DomainResult<ChannelId>> CreateGroupAsync(CreateGroupCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.Title))
        {
            return DomainResult<ChannelId>.Failure(new DomainError("INVALID_NAME", "Group title cannot be empty."));
        }

        GroupDescription? description = null;
        if (command.Description is not null)
        {
            var descriptionResult = GroupDescription.Create(command.Description);
            if (descriptionResult.IsFailure)
            {
                return DomainResult<ChannelId>.Failure(descriptionResult.Error!);
            }

            description = descriptionResult.Value;
        }

        var consentedInvitees = new List<PublicIdentityId>();
        if (command.Invitees is not null)
        {
            foreach (var inviteeId in command.Invitees)
            {
                var consentResult = await ValidateInviteeConsentAsync(command.CreatorId, inviteeId, ct).ConfigureAwait(false);
                if (consentResult.IsFailure)
                {
                    _logger.LogWarning(
                        "Skipping initial group invitee {InviteeId} for creator {CreatorId}: {ErrorCode} - {ErrorDescription}",
                        inviteeId,
                        command.CreatorId,
                        consentResult.Error!.Code,
                        consentResult.Error.Description);
                    continue;
                }

                consentedInvitees.Add(inviteeId);
            }
        }

        // 1. Key material generation/derivation via the ZKGroup crypto port.
        var material = _zkGroupCrypto.GenerateGroupMaterial();

        var channelId = ChannelId.New();
        var creatorCredentialResult = await TryBuildLocalProfileCredentialAsync(
            channelId, command.Relay, command.CreatorId, ct).ConfigureAwait(false);
        if (creatorCredentialResult.IsFailure)
        {
            _logger.LogWarning(
                "Proceeding without group profile credential for {OwnerId} in {ChannelId}: {ErrorCode} - {ErrorDescription}",
                command.CreatorId,
                channelId,
                creatorCredentialResult.Error!.Code,
                creatorCredentialResult.Error.Description);
        }

        var relayEntry = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(entry => entry.Endpoint == command.Relay);
        if (relayEntry == null)
        {
            return DomainResult<ChannelId>.Failure(new DomainError(
                "RELAY_NOT_FOUND", $"No linked relay matches group endpoint {command.Relay}."));
        }
        var relayIdentityId = relayEntry.RelayIdentityId;

        // GV2 group profile: the optional genesis avatar is sanitized and blob-uploaded
        // before genesis so the encrypted reference lands in the relay ledger's epoch-0
        // state — no post-create mutation is required for the initial profile.
        GroupAvatarState genesisAvatar = new GroupAvatarState.None();
        EncryptedFieldBytes? encryptedAvatar = null;
        if (command.Avatar is not null)
        {
            var prepared = await PrepareGenesisAvatarUploadAsync(
                channelId, command.CreatorId, command.Relay, command.Avatar, ct).ConfigureAwait(false);
            if (prepared.IsFailure)
            {
                return DomainResult<ChannelId>.Failure(prepared.Error!);
            }

            genesisAvatar = new GroupAvatarState.Custom(prepared.Value!);
            encryptedAvatar = _wireCodec.EncryptAvatar(prepared.Value!, material.BlobKey, channelId);
        }

        var encryptedDescription = description is not null
            ? _wireCodec.EncryptDescription(description.Value, material.BlobKey, channelId)
            : (EncryptedFieldBytes?)null;

        var creatorCredential = creatorCredentialResult.IsSuccess ? creatorCredentialResult.Value : null;
        var genesisResult = creatorCredential is not null
            ? GroupChannel.CreateGenesis(
                channelId,
                command.CreatorId,
                command.Title,
                creatorCredential,
                _cryptoEngine,
                _timeProvider,
                command.Relay,
                initialInvitees: consentedInvitees,
                relayIdentityId: relayIdentityId,
                avatar: genesisAvatar,
                description: description)
            : GroupChannel.CreateGenesis(
                channelId,
                command.CreatorId,
                command.Title,
                _timeProvider,
                command.Relay,
                initialInvitees: consentedInvitees,
                relayIdentityId: relayIdentityId,
                avatar: genesisAvatar,
                description: description);
        if (genesisResult.IsFailure)
        {
            return DomainResult<ChannelId>.Failure(genesisResult.Error);
        }

        var group = genesisResult.Value!;

        var credentialsResult = GroupCredentials.CreateGenesis(
            channelId,
            material.MasterKey,
            material.PublicParams,
            material.BlobKey);
        if (credentialsResult.IsFailure)
        {
            return DomainResult<ChannelId>.Failure(credentialsResult.Error);
        }

        // 2. Commit structured genesis state to the relay at revision 0.
        var encryptedTitle = _wireCodec.EncryptTitle(group.Name, material.BlobKey, channelId);
        var encryptedTimer = _wireCodec.EncryptDisappearingTimer(
            group.DisappearingMessageTimerSeconds, material.BlobKey, channelId);
        var creatorCiphertext = _zkGroupCrypto.EncryptAci(material.MasterKey, command.CreatorId);
        var creatorEncryptedProfile = creatorCredential is not null
            ? _wireCodec.EncryptMemberProfile(creatorCredential, material.BlobKey, channelId, creatorCiphertext)
            : null;
        var initialPending = group.PendingMembers
            .Select(m => (_zkGroupCrypto.EncryptAci(material.MasterKey, m.Id), m.Role))
            .ToArray();

        var presentationResult = await CreatePresentationAsync(
            command.Relay, command.CreatorId, material.MasterKey, ct).ConfigureAwait(false);
        if (presentationResult.IsFailure)
        {
            return DomainResult<ChannelId>.Failure(presentationResult.Error);
        }

        var createResult = await _relayClient.CreateGroupAsync(
            new CreateGroupRelayRequest(
                channelId,
                command.Relay,
                material.PublicParams,
                presentationResult.Value!.Presentation,
                encryptedTitle,
                encryptedTimer,
                creatorEncryptedProfile,
                initialPending,
                encryptedAvatar,
                encryptedDescription),
            ct).ConfigureAwait(false);
        if (createResult.IsFailure)
        {
            return DomainResult<ChannelId>.Failure(createResult.Error);
        }

        // 3. Persist local state only after relay commit succeeds. Pin the
        // channel→relay binding here — registering it before genesis commits
        // would leak a stale binding for a channel that never materialized.
        await _persistenceUnit.SaveGroupAndCredentialsAsync(group, credentialsResult.Value!, ct).ConfigureAwait(false);
        _channelRelayResolver.RegisterRelayForChannel(channelId, command.Relay);
        await TryIngestEndorsementsAsync(
            channelId,
            command.CreatorId,
            createResult.Value!.GroupSendEndorsements,
            presentationResult.Value!.ServerPublicParams,
            ct).ConfigureAwait(false);
        await DrainDomainEventsAsync(group, ct).ConfigureAwait(false);
        await _eventPublisher.PublishAsync(new GroupRosterSynchronizedApplicationEvent(
            channelId, command.CreatorId, group.CurrentEpoch, _timeProvider.UtcNow), ct).ConfigureAwait(false);

        // 4. Send invitations over pairwise channels. Zero SKDMs are distributed.
        // Best-effort per invitee: the group is already committed on the relay and persisted
        // locally, so a failed session or send must not fail creation (a retry would duplicate
        // the relay group). Undelivered invitations can be re-sent when the inviter retries.
        ulong expiresAtUnixMs = (ulong)(_timeProvider.UtcNow + InvitationTtl).ToUnixTimeMilliseconds();
        var directoryEntries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var relaySigningKey = directoryEntries
            .FirstOrDefault(e => e.Endpoint == command.Relay)?.RelaySigningPublicKey;
        if (relaySigningKey is null)
        {
            return DomainResult<ChannelId>.Failure(new DomainError(
                "RELAY_SIGNING_KEY_MISSING", "The group relay has no pinned signing key in the directory."));
        }

        foreach (var invitee in command.Invitees ?? Array.Empty<PublicIdentityId>())
        {
            if (invitee == command.CreatorId)
            {
                continue;
            }

            // The envelope must be correlated with the pairwise direct channel, not the
            // group channel: the invitee has no group channel in their local repository
            // yet, so a group-channel correlation id would break ingress/channel-lock
            // correlation for this RelayedOneToOne envelope in real transport runs.
            var directChannel = await _channelRepo.GetDirectByPeerAsync(command.CreatorId, invitee, ct).ConfigureAwait(false);
            if (directChannel is null)
            {
                _logger.LogWarning(
                    "Group invitation for {InviteeId} skipped: no pairwise direct channel exists (group {ChannelId}).",
                    invitee, channelId);
                continue;
            }

            var dto = new GroupInvitationDto(
                InvitationId.New(),
                channelId,
                command.Title,
                command.Relay.Value,
                expiresAtUnixMs,
                Members: command.Invitees,
                GroupMasterKey: material.MasterKey.Span.ToArray(),
                ZkGroupPublicParams: material.PublicParams.Span.ToArray(),
                Revision: 0,
                RelaySigningPublicKey: relaySigningKey);

            await SendGroupInvitationPairwiseAsync(directChannel, command.CreatorId, invitee, dto, ct).ConfigureAwait(false);
        }

        return DomainResult<ChannelId>.Success(channelId);
    }

    public async ValueTask<DomainResult> AcceptGroupInvitationAsync(AcceptGroupInvitationCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var invitation = await _invitationRepo.GetByIdAsync(command.AccepterId, command.InvitationId, ct).ConfigureAwait(false);
        if (invitation is null)
        {
            return DomainResult.Failure(new DomainError("INVITATION_NOT_FOUND", "Group invitation was not found."));
        }

        ulong nowMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();
        if (invitation.Status != GroupInvitationStatus.Pending)
        {
            return DomainResult.Failure(PendingGroupInvitation.InvalidStateTransitionError);
        }

        if (nowMs >= invitation.ExpiresAtUnixMs)
        {
            return DomainResult.Failure(PendingGroupInvitation.InvitationExpiredError);
        }

        if (invitation.GroupMasterKey is null || invitation.ZkGroupPublicParams is null || string.IsNullOrWhiteSpace(invitation.RelayEndpoint))
        {
            return DomainResult.Failure(new DomainError(
                "INVITATION_INCOMPLETE", "Invitation is missing the key material or relay info required for self-promotion."));
        }

        // Pinned relay signing-key verification (TOFU): the registered directory entry
        // for the canonical relay identity must exist and pin the identical key —
        // an absent or different key fails closed.
        var canonicalRelayId = RelayRegistration.DeriveRelayIdentityId(invitation.RelaySigningPublicKey);
        var directoryEntries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var pinnedEntry = directoryEntries.FirstOrDefault(e => e.RelayIdentityId == canonicalRelayId);
        if (pinnedEntry?.RelaySigningPublicKey is null ||
            !CryptographicOperations.FixedTimeEquals(
                pinnedEntry.RelaySigningPublicKey.Span, invitation.RelaySigningPublicKey.Span))
        {
            return DomainResult.Failure(new DomainError(
                "RELAY_SIGNING_KEY_MISMATCH", "Invitation relay signing key does not match the pinned relay key."));
        }

        using var masterKey = GroupMasterKey.FromSpan(invitation.GroupMasterKey);
        using var blobKey = _zkGroupCrypto.DeriveBlobKey(masterKey);
        var relayEndpoint = RelayEndpoint.Parse(invitation.RelayEndpoint);
        var presentationResult = await CreatePresentationAsync(
            relayEndpoint, command.AccepterId, masterKey, ct).ConfigureAwait(false);
        if (presentationResult.IsFailure)
        {
            return DomainResult.Failure(presentationResult.Error);
        }

        var presentation = presentationResult.Value!;

        SignedGroupChangeBytes? signedChange = null;
        GroupChannel? committedGroup = null;
        GroupStateRelaySnapshot? committedSnapshot = null;
        GroupSendEndorsementsResponseBytes? committedEndorsements = null;
        GroupChangeRelayResult? applyOutcome = null;

        for (var attempt = 0; attempt < MaxEpochConflictRetries; attempt++)
        {
            // Fetch current relay state with the invitee's membership presentation.
            var fetchResult = await _relayClient.FetchGroupStateAsync(
                invitation.TargetGroupChannelId, relayEndpoint, presentation.Presentation, ct).ConfigureAwait(false);
            if (fetchResult.IsFailure)
            {
                return DomainResult.Failure(fetchResult.Error);
            }

            var snapshot = fetchResult.Value!;
            committedSnapshot = snapshot;

            var hydratedResult = GroupStateSynchronizer.HydrateMembersFromSnapshot(
                invitation.TargetGroupChannelId,
                masterKey,
                blobKey,
                snapshot,
                _zkGroupCrypto,
                _wireCodec,
                _cryptoEngine);
            if (hydratedResult.IsFailure)
            {
                return DomainResult.Failure(hydratedResult.Error);
            }

            var (title, disappearingMessageTimerSeconds, members, avatar, description) = hydratedResult.Value;
            var group = GroupChannel.Rehydrate(
                invitation.TargetGroupChannelId,
                title,
                snapshot.Revision,
                _timeProvider.UtcNow,
                _timeProvider.UtcNow,
                members,
                payloads: null,
                relayEndpoint,
                disappearingMessageTimerSeconds,
                canonicalRelayId,
                avatar,
                description);

            // Invitee self-promotion; no inviter involvement required (session-flow §7.2).
            var accepterCredentialResult = await TryBuildLocalProfileCredentialAsync(
                invitation.TargetGroupChannelId, relayEndpoint, command.AccepterId, ct).ConfigureAwait(false);
            if (accepterCredentialResult.IsFailure)
            {
                _logger.LogWarning(
                    "Proceeding without group profile credential for {OwnerId} in {ChannelId}: {ErrorCode} - {ErrorDescription}",
                    command.AccepterId,
                    invitation.TargetGroupChannelId,
                    accepterCredentialResult.Error!.Code,
                    accepterCredentialResult.Error.Description);
            }

            var accepterCredential = accepterCredentialResult.IsSuccess ? accepterCredentialResult.Value : null;
            var promoteResult = accepterCredential is not null
                ? group.PromotePendingMember(command.AccepterId, accepterCredential, _cryptoEngine, _timeProvider)
                : group.PromotePendingMember(command.AccepterId, _timeProvider);
            if (promoteResult.IsFailure)
            {
                return DomainResult.Failure(promoteResult.Error);
            }

            var selfCiphertext = _zkGroupCrypto.EncryptAci(masterKey, command.AccepterId);
            var encryptedProfile = accepterCredential is not null
                ? _wireCodec.EncryptMemberProfile(
                    accepterCredential, blobKey, invitation.TargetGroupChannelId, selfCiphertext)
                : null;

            var applyResult = await _relayClient.ApplyGroupChangeAsync(
                new ApplyGroupChangeRelayRequest(
                    invitation.TargetGroupChannelId,
                    relayEndpoint,
                    snapshot.Revision,
                    presentation.Presentation,
                    new RelayMutationDelta.PromotePending(encryptedProfile)),
                ct).ConfigureAwait(false);

            if (applyResult.IsFailure)
            {
                if (applyResult.Error.Code == "EPOCH_CONFLICT" && attempt < MaxEpochConflictRetries - 1)
                {
                    continue;
                }

                return DomainResult.Failure(applyResult.Error);
            }

            applyOutcome = applyResult.Value;
            committedGroup = group;
            break;
        }

        if (committedGroup is null || applyOutcome?.SignedGroupChange is null)
        {
            return DomainResult.Failure(new DomainError("EPOCH_CONFLICT", "Failed to commit self-promotion after epoch conflict retries."));
        }

        signedChange = applyOutcome.SignedGroupChange;
        committedEndorsements = applyOutcome.GroupSendEndorsements;

        // Only after relay commit succeeds: mark accepted, persist local state.
        var acceptResult = invitation.Accept(nowMs);
        if (acceptResult.IsFailure)
        {
            return acceptResult;
        }

        await _invitationRepo.UpdateAsync(invitation, ct).ConfigureAwait(false);

        var persistedBlobKey = _zkGroupCrypto.DeriveBlobKey(masterKey);
        var credentials = new GroupCredentials(
            invitation.TargetGroupChannelId,
            GroupMasterKey.FromSpan(invitation.GroupMasterKey),
            ZkGroupPublicParams.FromSpan(invitation.ZkGroupPublicParams),
            persistedBlobKey,
            committedGroup.CurrentEpoch);
        await _persistenceUnit.SaveGroupAndCredentialsAsync(committedGroup, credentials, ct).ConfigureAwait(false);
        await TryIngestEndorsementsAsync(
            invitation.TargetGroupChannelId,
            command.AccepterId,
            committedEndorsements,
            presentation.ServerPublicParams,
            ct).ConfigureAwait(false);

        await DrainDomainEventsAsync(committedGroup, ct).ConfigureAwait(false);
        await _eventPublisher.PublishAsync(new GroupRosterSynchronizedApplicationEvent(
            invitation.TargetGroupChannelId, command.AccepterId, committedGroup.CurrentEpoch, _timeProvider.UtcNow), ct).ConfigureAwait(false);
        await FanOutGroupChangeAsync(committedGroup, command.AccepterId, signedChange, ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> DeclineGroupInvitationAsync(DeclineGroupInvitationCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var invitation = await _invitationRepo.GetByIdAsync(command.DeclinerId, command.InvitationId, ct).ConfigureAwait(false);
        if (invitation is null)
        {
            return DomainResult.Failure(new DomainError("INVITATION_NOT_FOUND", "Group invitation was not found."));
        }

        ulong nowMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();
        if (invitation.Status != GroupInvitationStatus.Pending)
        {
            return DomainResult.Failure(PendingGroupInvitation.InvalidStateTransitionError);
        }

        if (nowMs >= invitation.ExpiresAtUnixMs)
        {
            return DomainResult.Failure(PendingGroupInvitation.InvitationExpiredError);
        }

        if (invitation.GroupMasterKey is null || string.IsNullOrWhiteSpace(invitation.RelayEndpoint))
        {
            return DomainResult.Failure(new DomainError(
                "INVITATION_INCOMPLETE", "Invitation is missing the key material or relay info required for decline."));
        }

        using var masterKey = GroupMasterKey.FromSpan(invitation.GroupMasterKey);
        using var blobKey = _zkGroupCrypto.DeriveBlobKey(masterKey);
        var relayEndpoint = RelayEndpoint.Parse(invitation.RelayEndpoint);
        var presentationResult = await CreatePresentationAsync(
            relayEndpoint, command.DeclinerId, masterKey, ct).ConfigureAwait(false);
        if (presentationResult.IsFailure)
        {
            return DomainResult.Failure(presentationResult.Error);
        }

        var presentation = presentationResult.Value!;

        var committed = false;
        for (var attempt = 0; attempt < MaxEpochConflictRetries && !committed; attempt++)
        {
            var fetchResult = await _relayClient.FetchGroupStateAsync(
                invitation.TargetGroupChannelId, relayEndpoint, presentation.Presentation, ct).ConfigureAwait(false);
            if (fetchResult.IsFailure)
            {
                return DomainResult.Failure(fetchResult.Error);
            }

            var snapshot = fetchResult.Value!;
            var hydratedResult = GroupStateSynchronizer.HydrateMembersFromSnapshot(
                invitation.TargetGroupChannelId,
                masterKey,
                blobKey,
                snapshot,
                _zkGroupCrypto,
                _wireCodec,
                _cryptoEngine);
            if (hydratedResult.IsFailure)
            {
                return DomainResult.Failure(hydratedResult.Error);
            }

            var (title, disappearingMessageTimerSeconds, members, avatar, description) = hydratedResult.Value;
            var group = GroupChannel.Rehydrate(
                invitation.TargetGroupChannelId,
                title,
                snapshot.Revision,
                _timeProvider.UtcNow,
                _timeProvider.UtcNow,
                members,
                payloads: null,
                relayEndpoint,
                disappearingMessageTimerSeconds,
                RelayRegistration.DeriveRelayIdentityId(invitation.RelaySigningPublicKey),
                avatar,
                description);

            // Self-decline; the DeletePending mutation drops the decliner from the relay ledger.
            var declineResult = group.DeclineInvitation(command.DeclinerId, _timeProvider);
            if (declineResult.IsFailure)
            {
                return DomainResult.Failure(declineResult.Error);
            }

            var selfCiphertext = _zkGroupCrypto.EncryptAci(masterKey, command.DeclinerId);
            var applyResult = await _relayClient.ApplyGroupChangeAsync(
                new ApplyGroupChangeRelayRequest(
                    invitation.TargetGroupChannelId,
                    relayEndpoint,
                    snapshot.Revision,
                    presentation.Presentation,
                    new RelayMutationDelta.DeletePending(selfCiphertext)),
                ct).ConfigureAwait(false);

            if (applyResult.IsFailure)
            {
                if (applyResult.Error.Code == "EPOCH_CONFLICT" && attempt < MaxEpochConflictRetries - 1)
                {
                    continue;
                }

                return DomainResult.Failure(applyResult.Error);
            }

            committed = true;
        }

        if (!committed)
        {
            return DomainResult.Failure(new DomainError("EPOCH_CONFLICT", "Failed to commit decline after epoch conflict retries."));
        }

        // Only after relay commit succeeds: mark declined and purge unknown-group messages.
        var markResult = invitation.Decline(nowMs);
        if (markResult.IsFailure)
        {
            return markResult;
        }

        await _invitationRepo.UpdateAsync(invitation, ct).ConfigureAwait(false);

        var cached = await _unknownGroupCache.GetByChannelIdAsync(invitation.TargetGroupChannelId, ct).ConfigureAwait(false);
        foreach (var record in cached)
        {
            await _unknownGroupCache.RemoveAsync(record.Id, ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> EvictGroupMemberAsync(EvictGroupMemberCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var commitResult = await CommitGroupMutationAsync(
            command.ChannelId,
            command.ActorId,
            (g, mk, _) =>
            {
                var r = g.RemoveMember(command.ActorId, command.TargetMemberId, _timeProvider);
                return r.IsFailure
                    ? DomainResult<RelayMutationDelta>.Failure(r.Error!)
                    : DomainResult<RelayMutationDelta>.Success(
                        new RelayMutationDelta.DeleteMember(_zkGroupCrypto.EncryptAci(mk, command.TargetMemberId)));
            },
            allowNoOpWhenEpochUnchanged: false,
            ct).ConfigureAwait(false);

        if (commitResult.IsFailure)
        {
            return DomainResult.Failure(commitResult.Error!);
        }

        var (committedGroup, signedChange) = commitResult.Value;
        await _eventPublisher.PublishAsync(new GroupMemberRemovedApplicationEvent(
            command.ChannelId,
            command.TargetMemberId,
            committedGroup!.CurrentEpoch,
            _timeProvider.UtcNow), ct).ConfigureAwait(false);
        await _eventPublisher.PublishAsync(new GroupStateChangedApplicationEvent(
            command.ChannelId,
            command.ActorId,
            committedGroup.CurrentEpoch,
            GroupLedgerMutationKind.DeleteMember,
            _timeProvider.UtcNow), ct).ConfigureAwait(false);

        await _keyDistributionService.InvalidateSenderKeyAsync(command.ChannelId, command.ActorId, ct).ConfigureAwait(false);
        await FanOutGroupChangeAsync(committedGroup, command.ActorId, signedChange!, ct, command.TargetMemberId).ConfigureAwait(false);

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> RenameGroupAsync(RenameGroupCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var commitResult = await CommitGroupMutationAsync(
            command.ChannelId,
            command.ActorId,
            (g, _, bk) =>
            {
                var r = g.RenameGroup(command.ActorId, command.NewTitle, _timeProvider);
                return r.IsFailure
                    ? DomainResult<RelayMutationDelta>.Failure(r.Error!)
                    : DomainResult<RelayMutationDelta>.Success(
                        new RelayMutationDelta.SetTitle(_wireCodec.EncryptTitle(g.Name, bk, g.Id)));
            },
            allowNoOpWhenEpochUnchanged: true,
            ct).ConfigureAwait(false);

        if (commitResult.IsFailure)
        {
            return DomainResult.Failure(commitResult.Error!);
        }

        var (committedGroup, signedChange) = commitResult.Value;
        if (signedChange is not null)
        {
            await _eventPublisher.PublishAsync(new GroupStateChangedApplicationEvent(
                command.ChannelId,
                command.ActorId,
                committedGroup!.CurrentEpoch,
                GroupLedgerMutationKind.ModifyTitle,
                _timeProvider.UtcNow), ct).ConfigureAwait(false);
            await FanOutGroupChangeAsync(committedGroup!, command.ActorId, signedChange, ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> SetGroupDisappearingTimerAsync(
        ChannelId channelId,
        PublicIdentityId actorId,
        uint? timerSeconds,
        CancellationToken ct = default)
    {
        var commitResult = await CommitGroupMutationAsync(
            channelId,
            actorId,
            (g, _, bk) =>
            {
                var r = g.SetDisappearingMessageTimer(actorId, timerSeconds, _timeProvider);
                return r.IsFailure
                    ? DomainResult<RelayMutationDelta>.Failure(r.Error!)
                    : DomainResult<RelayMutationDelta>.Success(
                        new RelayMutationDelta.SetDisappearingTimer(
                            _wireCodec.EncryptDisappearingTimer(g.DisappearingMessageTimerSeconds, bk, g.Id)));
            },
            allowNoOpWhenEpochUnchanged: true,
            ct).ConfigureAwait(false);

        if (commitResult.IsFailure)
        {
            return DomainResult.Failure(commitResult.Error!);
        }

        var (committedGroup, signedChange) = commitResult.Value;
        if (signedChange is not null)
        {
            await _eventPublisher.PublishAsync(new GroupStateChangedApplicationEvent(
                channelId,
                actorId,
                committedGroup!.CurrentEpoch,
                GroupLedgerMutationKind.ModifyTimer,
                _timeProvider.UtcNow), ct).ConfigureAwait(false);
            await FanOutGroupChangeAsync(committedGroup!, actorId, signedChange, ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> SetGroupAvatarAsync(SetGroupAvatarCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        EncryptedGroupAvatar? avatar = null;
        if (command.Avatar is not null)
        {
            // Fail fast before any upload: the channel must exist locally, have a
            // relay, and the actor must be an active admin (the domain re-checks this
            // inside the commit — this is only to avoid a wasted blob upload).
            var group = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct).ConfigureAwait(false);
            if (group is null)
            {
                return DomainResult.Failure(new DomainError(DomainErrorCodes.ChannelNotFound, "Group channel was not found."));
            }

            if (group.RelayEndpoint is null)
            {
                return DomainResult.Failure(new DomainError(DomainErrorCodes.CredentialsNotFound, "Group channel has no relay endpoint."));
            }

            if (!group.ActiveMembers.Any(m => m.Id == command.ActorId && m.Role == ChannelRole.Admin))
            {
                return DomainResult.Failure(new DomainError("UNAUTHORIZED_ROLE", "Only active channel admins can change the group avatar."));
            }

            var prepared = await PrepareAvatarUploadAsync(
                command.ChannelId, group.RelayEndpoint, command.Avatar, ct).ConfigureAwait(false);
            if (prepared.IsFailure)
            {
                return DomainResult.Failure(prepared.Error!);
            }

            avatar = prepared.Value!;
        }

        var commitResult = await CommitGroupMutationAsync(
            command.ChannelId,
            command.ActorId,
            (g, _, bk) =>
            {
                GroupAvatarState newState = avatar is not null
                    ? new GroupAvatarState.Custom(avatar)
                    : new GroupAvatarState.None();
                var r = g.SetAvatar(command.ActorId, newState, _timeProvider);
                return r.IsFailure
                    ? DomainResult<RelayMutationDelta>.Failure(r.Error!)
                    : DomainResult<RelayMutationDelta>.Success(
                        new RelayMutationDelta.SetAvatar(
                            avatar is not null ? _wireCodec.EncryptAvatar(avatar, bk, g.Id) : null));
            },
            allowNoOpWhenEpochUnchanged: true,
            ct).ConfigureAwait(false);

        if (commitResult.IsFailure)
        {
            return DomainResult.Failure(commitResult.Error!);
        }

        var (committedGroup, signedChange) = commitResult.Value;
        if (signedChange is not null)
        {
            await _eventPublisher.PublishAsync(new GroupStateChangedApplicationEvent(
                command.ChannelId,
                command.ActorId,
                committedGroup!.CurrentEpoch,
                GroupLedgerMutationKind.ModifyAvatar,
                _timeProvider.UtcNow), ct).ConfigureAwait(false);
            await FanOutGroupChangeAsync(committedGroup!, command.ActorId, signedChange, ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> SetGroupDescriptionAsync(SetGroupDescriptionCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        GroupDescription? description = null;
        if (!string.IsNullOrWhiteSpace(command.Description))
        {
            var descriptionResult = GroupDescription.Create(command.Description);
            if (descriptionResult.IsFailure)
            {
                return DomainResult.Failure(descriptionResult.Error!);
            }

            description = descriptionResult.Value;
        }

        var commitResult = await CommitGroupMutationAsync(
            command.ChannelId,
            command.ActorId,
            (g, _, bk) =>
            {
                var r = g.SetDescription(command.ActorId, description, _timeProvider);
                return r.IsFailure
                    ? DomainResult<RelayMutationDelta>.Failure(r.Error!)
                    : DomainResult<RelayMutationDelta>.Success(
                        new RelayMutationDelta.SetDescription(
                            description is not null ? _wireCodec.EncryptDescription(description.Value, bk, g.Id) : null));
            },
            allowNoOpWhenEpochUnchanged: true,
            ct).ConfigureAwait(false);

        if (commitResult.IsFailure)
        {
            return DomainResult.Failure(commitResult.Error!);
        }

        var (committedGroup, signedChange) = commitResult.Value;
        if (signedChange is not null)
        {
            await _eventPublisher.PublishAsync(new GroupStateChangedApplicationEvent(
                command.ChannelId,
                command.ActorId,
                committedGroup!.CurrentEpoch,
                GroupLedgerMutationKind.ModifyDescription,
                _timeProvider.UtcNow), ct).ConfigureAwait(false);
            await FanOutGroupChangeAsync(committedGroup!, command.ActorId, signedChange, ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    /// <summary>
    /// Sanitizes a caller-supplied avatar image (metadata stripped, format sniffed,
    /// size-bounded), uploads it as an encrypted blob on the group's relay, and
    /// returns the domain <see cref="EncryptedGroupAvatar"/> descriptor. For
    /// post-genesis channels whose relay binding may safely be pinned up front.
    /// </summary>
    private Task<DomainResult<EncryptedGroupAvatar>> PrepareAvatarUploadAsync(
        ChannelId channelId,
        RelayEndpoint relayEndpoint,
        GroupAvatarUpload upload,
        CancellationToken ct)
    {
        // Point the channel's blob uploads at the group's own relay — the default
        // resolver URI may belong to a different host.
        _channelRelayResolver.RegisterRelayForChannel(channelId, relayEndpoint);
        return PrepareAvatarUploadCoreAsync(
            channelId,
            upload,
            request => _blobStorage.UploadBlobAsync(request, progress: null, ct),
            ct);
    }

    /// <summary>
    /// Genesis variant of <see cref="PrepareAvatarUploadAsync"/>: the channel is not
    /// yet persisted, so the channel-existence check in the standard upload path
    /// cannot resolve it. The creator's active mailbox binding on the group's relay
    /// authorizes the upload directly, and no channel→relay registration is made —
    /// the binding is pinned only after genesis commits successfully.
    /// </summary>
    private Task<DomainResult<EncryptedGroupAvatar>> PrepareGenesisAvatarUploadAsync(
        ChannelId channelId,
        PublicIdentityId initiatorId,
        RelayEndpoint relayEndpoint,
        GroupAvatarUpload upload,
        CancellationToken ct)
        => PrepareAvatarUploadCoreAsync(
            channelId,
            upload,
            request => _blobStorage.UploadGenesisBlobAsync(request, initiatorId, relayEndpoint, progress: null, ct),
            ct);

    private async Task<DomainResult<EncryptedGroupAvatar>> PrepareAvatarUploadCoreAsync(
        ChannelId channelId,
        GroupAvatarUpload upload,
        Func<BlobUploadRequest, ValueTask<DomainResult<BlobUploadResult>>> uploadAsync,
        CancellationToken ct)
    {
        var sanitized = await AvatarImageSanitizer.SanitizeAsync(
            upload.ImageStream, GroupAvatarImageRules.MaxAvatarImageBytes, ct).ConfigureAwait(false);
        if (sanitized.IsFailure)
        {
            return DomainResult<EncryptedGroupAvatar>.Failure(sanitized.Error!);
        }

        var image = sanitized.Value!;

        var uploadResult = await uploadAsync(
            new BlobUploadRequest(
                new MemoryStream(image.Data, writable: false),
                image.MimeType,
                image.Data.Length,
                channelId,
                GroupAvatarImageRules.AvatarTimeToLive,
                Width: image.Width,
                Height: image.Height)).ConfigureAwait(false);
        if (uploadResult.IsFailure)
        {
            return DomainResult<EncryptedGroupAvatar>.Failure(uploadResult.Error!);
        }

        var reference = uploadResult.Value!.Reference;
        var serialized = _avatarReferenceSerializer.Serialize(reference);
        if (serialized.IsFailure)
        {
            return DomainResult<EncryptedGroupAvatar>.Failure(serialized.Error!);
        }

        return DomainResult<EncryptedGroupAvatar>.Success(new EncryptedGroupAvatar(
            serialized.Value!,
            reference.PlaintextSizeBytes,
            reference.MimeType,
            reference.Width,
            reference.Height));
    }

    public async ValueTask<DomainResult> ApplyInboundGroupChangeAsync(ApplyInboundGroupChangeCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var group = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct).ConfigureAwait(false);
        if (group is null)
        {
            return DomainResult.Success();
        }

        var preActiveIds = group.ActiveMembers.Select(m => m.Id).ToHashSet();
        var relaySigningKey = group.RelayEndpoint is null
            ? null
            : (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
                .FirstOrDefault(r => r.Endpoint == group.RelayEndpoint)
                ?.RelaySigningPublicKey;

        var reconcileResult = await _groupStateSynchronizer.ReconcileFromRelayAsync(
            command.ChannelId, command.LocalMemberId, ct).ConfigureAwait(false);
        if (reconcileResult.IsFailure)
        {
            return reconcileResult;
        }

        var updatedGroup = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct).ConfigureAwait(false);
        bool memberRemoved = updatedGroup is null ||
            preActiveIds.Any(id => !updatedGroup.ActiveMembers.Any(m => m.Id == id));

        if (memberRemoved || IsRemovalOrUnverifiedMutation(command.SignedGroupChange, command.ChannelId, relaySigningKey))
        {
            await _keyDistributionService.InvalidateSenderKeyAsync(command.ChannelId, command.LocalMemberId, ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> ChangeMemberRoleAsync(ChangeGroupMemberRoleCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var commitResult = await CommitGroupMutationAsync(
            command.ChannelId,
            command.ActorId,
            (g, mk, _) =>
            {
                var r = g.ChangeMemberRole(command.ActorId, command.TargetMemberId, command.NewRole, _timeProvider);
                return r.IsFailure
                    ? DomainResult<RelayMutationDelta>.Failure(r.Error!)
                    : DomainResult<RelayMutationDelta>.Success(
                        new RelayMutationDelta.ModifyRole(
                            _zkGroupCrypto.EncryptAci(mk, command.TargetMemberId), command.NewRole));
            },
            allowNoOpWhenEpochUnchanged: true,
            ct).ConfigureAwait(false);

        if (commitResult.IsFailure)
        {
            return DomainResult.Failure(commitResult.Error!);
        }

        var (committedGroup, signedChange) = commitResult.Value;
        if (signedChange is not null)
        {
            await _eventPublisher.PublishAsync(new GroupStateChangedApplicationEvent(
                command.ChannelId,
                command.ActorId,
                committedGroup!.CurrentEpoch,
                GroupLedgerMutationKind.ModifyRole,
                _timeProvider.UtcNow), ct).ConfigureAwait(false);
            await FanOutGroupChangeAsync(committedGroup!, command.ActorId, signedChange, ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult<InvitationId>> InviteGroupMemberAsync(InviteGroupMemberCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var credentials = await _credentialsRepo.GetAsync(command.ChannelId, ct).ConfigureAwait(false);
        if (credentials is null || credentials.LocalBlobKey is null)
        {
            return DomainResult<InvitationId>.Failure(new DomainError(DomainErrorCodes.CredentialsNotFound, "Group credentials or relay endpoint missing."));
        }

        var consentResult = await ValidateInviteeConsentAsync(command.ActorId, command.InviteeId, ct).ConfigureAwait(false);
        if (consentResult.IsFailure)
        {
            return DomainResult<InvitationId>.Failure(consentResult.Error!);
        }

        var directChannel = consentResult.Value!;

        var existingGroup = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct).ConfigureAwait(false);
        GroupChannel? committedGroup = null;
        if (existingGroup is not null &&
            existingGroup.PendingMembers.Any(m => m.Id == command.InviteeId) &&
            existingGroup.ActiveMembers.Any(m => m.Id == command.ActorId && m.Role == ChannelRole.Admin))
        {
            committedGroup = existingGroup;
        }
        else
        {
            var commitResult = await CommitGroupMutationAsync(
                command.ChannelId,
                command.ActorId,
                (g, mk, _) =>
                {
                    var r = g.InviteMember(command.ActorId, command.InviteeId, command.Role, _timeProvider);
                    return r.IsFailure
                        ? DomainResult<RelayMutationDelta>.Failure(r.Error!)
                        : DomainResult<RelayMutationDelta>.Success(
                            new RelayMutationDelta.AddPending(
                                _zkGroupCrypto.EncryptAci(mk, command.InviteeId), command.Role));
                },
                allowNoOpWhenEpochUnchanged: false,
                ct).ConfigureAwait(false);

            if (commitResult.IsFailure)
            {
                return DomainResult<InvitationId>.Failure(commitResult.Error!);
            }

            committedGroup = commitResult.Value.Item1;
            var signedChange = commitResult.Value.Item2;
            await _eventPublisher.PublishAsync(new GroupStateChangedApplicationEvent(
                command.ChannelId,
                command.ActorId,
                committedGroup!.CurrentEpoch,
                GroupLedgerMutationKind.AddPending,
                _timeProvider.UtcNow), ct).ConfigureAwait(false);
            await FanOutGroupChangeAsync(committedGroup!, command.ActorId, signedChange!, ct).ConfigureAwait(false);
        }

        var invitationId = InvitationId.New();
        ulong expiresAtUnixMs = (ulong)(_timeProvider.UtcNow + InvitationTtl).ToUnixTimeMilliseconds();
        var directoryEntries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        // committedGroup is non-null in both branches (existing group or successful commit).
        var group = committedGroup!;
        var relaySigningKey = directoryEntries
            .FirstOrDefault(e => e.Endpoint == group.RelayEndpoint)?.RelaySigningPublicKey;
        if (relaySigningKey is null)
        {
            return DomainResult<InvitationId>.Failure(new DomainError(
                "RELAY_SIGNING_KEY_MISSING", "The group relay has no pinned signing key in the directory."));
        }

        var dto = new GroupInvitationDto(
            invitationId,
            command.ChannelId,
            group.Name,
            group.RelayEndpoint!.Value,
            expiresAtUnixMs,
            Members: group.Members.Where(m => m.IsActive || m.IsInvited).Select(m => m.Id).ToArray(),
            GroupMasterKey: credentials.MasterKey.Span.ToArray(),
            ZkGroupPublicParams: credentials.PublicParams.Span.ToArray(),
            Revision: group.CurrentEpoch.Value,
            RelaySigningPublicKey: relaySigningKey);

        var sendResult = await SendGroupInvitationPairwiseAsync(directChannel, command.ActorId, command.InviteeId, dto, ct).ConfigureAwait(false);
        if (sendResult.IsFailure)
        {
            return DomainResult<InvitationId>.Failure(sendResult.Error!);
        }

        return DomainResult<InvitationId>.Success(invitationId);
    }

    public async ValueTask<DomainResult> UpdateOwnMemberProfileAsync(UpdateOwnGroupProfileCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var group = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct).ConfigureAwait(false);
        if (group is null)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.ChannelNotFound, "Group channel was not found."));
        }

        if (group.RelayEndpoint is null)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.CredentialsNotFound, "Group channel has no relay endpoint."));
        }

        var credResult = await TryBuildLocalProfileCredentialAsync(
            command.ChannelId, group.RelayEndpoint, command.ActorId, ct).ConfigureAwait(false);
        if (credResult.IsFailure)
        {
            return DomainResult.Failure(credResult.Error!);
        }

        var cred = credResult.Value!;
        if (group.ActiveMembers.FirstOrDefault(m => m.Id == command.ActorId)?.ProfileCredential is { } existing &&
            existing.Equals(cred))
        {
            cred.Zeroize();
            return DomainResult.Success();
        }

        var commitResult = await CommitGroupMutationAsync(
            command.ChannelId,
            command.ActorId,
            (g, mk, bk) =>
            {
                var r = g.UpdateMemberProfileCredential(command.ActorId, cred, _cryptoEngine, _timeProvider);
                if (r.IsFailure)
                {
                    return DomainResult<RelayMutationDelta>.Failure(r.Error!);
                }

                var selfCiphertext = _zkGroupCrypto.EncryptAci(mk, command.ActorId);
                return DomainResult<RelayMutationDelta>.Success(
                    new RelayMutationDelta.SetOwnProfileCredential(
                        _wireCodec.EncryptMemberProfile(cred, bk, g.Id, selfCiphertext)));
            },
            allowNoOpWhenEpochUnchanged: false,
            ct).ConfigureAwait(false);

        if (commitResult.IsFailure)
        {
            return DomainResult.Failure(commitResult.Error!);
        }

        var (committedGroup, signedChange) = commitResult.Value;
        await _eventPublisher.PublishAsync(new GroupStateChangedApplicationEvent(
            command.ChannelId,
            command.ActorId,
            committedGroup!.CurrentEpoch,
            GroupLedgerMutationKind.ModifyMemberProfile,
            _timeProvider.UtcNow), ct).ConfigureAwait(false);
        await FanOutGroupChangeAsync(committedGroup!, command.ActorId, signedChange!, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    private async Task<DomainResult<GroupMemberProfileCredential>> TryBuildLocalProfileCredentialAsync(
        ChannelId channelId, RelayEndpoint groupRelayEndpoint, PublicIdentityId ownerId, CancellationToken ct)
    {
        using var privKey = await _localIdentityKeyStore.GetIdentityPrivateKeyAsync(ownerId, ct).ConfigureAwait(false);
        var pubKey = await _localIdentityKeyStore.GetIdentityPublicKeyAsync(ownerId, ct).ConfigureAwait(false);
        using var profileKey = await _localIdentityKeyStore.GetProfileKeyAsync(ownerId, ct).ConfigureAwait(false);
        if (privKey is null || pubKey is null || profileKey is null)
        {
            return DomainResult<GroupMemberProfileCredential>.Failure(
                new DomainError("PROFILE_KEYS_MISSING", "Identity or profile key is missing for owner."));
        }

        var profile = await _identityProfileRepo.GetByIdAsync(ownerId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return DomainResult<GroupMemberProfileCredential>.Failure(
                new DomainError("PROFILE_NOT_INITIALIZED", "Owner identity profile has not been initialized."));
        }

        var locator = BlindedProfileLocator.Derive(pubKey, profileKey, _cryptoEngine);
        var fetchResult = await _profileDeliveryClient.FetchProfileAsync(
            groupRelayEndpoint.ToUri(), locator, ct).ConfigureAwait(false);
        if (fetchResult.IsFailure || fetchResult.Value.HostedRevision < profile.ProfileRevision)
        {
            return DomainResult<GroupMemberProfileCredential>.Failure(
                new DomainError(
                    "PROFILE_NOT_HOSTED",
                    $"Owner profile revision {profile.ProfileRevision} is not yet hosted on relay {groupRelayEndpoint.Value}."));
        }

        return DomainResult<GroupMemberProfileCredential>.Success(
            GroupMemberProfileCredential.CreateSigned(
                channelId, ownerId, profileKey.Span, pubKey, privKey.Span, fetchResult.Value.HostedRevision, _cryptoEngine));
    }

    public async ValueTask<DomainResult> ExpireStaleInvitationsAsync(CancellationToken ct = default)
    {
        // Expire inbound pending invitations past their TTL.
        var pendingInvitations = await _invitationRepo.GetAllPendingAsync(null, ct).ConfigureAwait(false);
        ulong nowMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();
        foreach (var invitation in pendingInvitations)
        {
            if (invitation.CheckExpiration(nowMs))
            {
                await _invitationRepo.UpdateAsync(invitation, ct).ConfigureAwait(false);
            }
        }

        // Expire invited members past the TTL in all local group aggregates (local-only transition).
        var identities = await _identityProfileRepo.GetAllAsync(ct).ConfigureAwait(false);
        var cutoff = _timeProvider.UtcNow - InvitationTtl;
        foreach (var identity in identities)
        {
            var groups = await _channelRepo.GetAllGroupsForOwnerAsync(identity.Id, ct).ConfigureAwait(false);
            foreach (var group in groups)
            {
                var mutated = false;
                foreach (var member in group.PendingMembers.ToList())
                {
                    if (member.State is MembershipState.Invited invited && invited.InvitedAtUtc <= cutoff)
                    {
                        var expireResult = group.ExpireInvitation(member.Id, _timeProvider);
                        if (expireResult.IsSuccess)
                        {
                            mutated = true;
                        }
                    }
                }

                if (mutated)
                {
                    await _channelRepo.SaveGroupAsync(group, ct).ConfigureAwait(false);
                    await DrainDomainEventsAsync(group, ct).ConfigureAwait(false);
                }
            }
        }

        return DomainResult.Success();
    }

    /// <summary>
    /// Reconciles the committed local aggregate against relay truth after an epoch conflict.
    /// Loads a fresh copy from the repository (never a dirty tentative instance), rebases it
    /// to the relay snapshot — restoring title, roster, and epoch — and persists it so the
    /// next retry attempt starts from accurate committed state. The domain rollback guard
    /// stays intact because the committed epoch is always at or behind the relay revision.
    /// </summary>
    private async Task<DomainResult<(GroupChannel? CommittedGroup, SignedGroupChangeBytes? SignedChange)>> CommitGroupMutationAsync(
        ChannelId channelId,
        PublicIdentityId actorId,
        Func<GroupChannel, GroupMasterKey, BlobKey, DomainResult<RelayMutationDelta>> mutateAndBuildDelta,
        bool allowNoOpWhenEpochUnchanged,
        CancellationToken ct)
    {
        var credentials = await _credentialsRepo.GetAsync(channelId, ct).ConfigureAwait(false);
        if (credentials is null || credentials.LocalBlobKey is null)
        {
            return DomainResult<(GroupChannel?, SignedGroupChangeBytes?)>.Failure(
                new DomainError(DomainErrorCodes.CredentialsNotFound, "Group credentials or relay endpoint missing."));
        }

        using var masterKeyCopy = GroupMasterKey.FromSpan(credentials.MasterKey.Span);

        GroupChannel? committedGroup = null;
        SignedGroupChangeBytes? signedChange = null;
        GroupSendEndorsementsResponseBytes? committedEndorsements = null;
        ServerPublicParamsBytes? committedServerPublicParams = null;
        var committed = false;

        for (var attempt = 0; attempt < MaxEpochConflictRetries && !committed; attempt++)
        {
            var group = await _channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
            if (group is null)
            {
                return DomainResult<(GroupChannel?, SignedGroupChangeBytes?)>.Failure(
                    new DomainError(DomainErrorCodes.ChannelNotFound, "Group channel was not found."));
            }

            if (group.RelayEndpoint is null)
            {
                return DomainResult<(GroupChannel?, SignedGroupChangeBytes?)>.Failure(
                    new DomainError(DomainErrorCodes.CredentialsNotFound, "Group credentials or relay endpoint missing."));
            }

            var presentationResult = await CreatePresentationAsync(
                group.RelayEndpoint, actorId, masterKeyCopy, ct).ConfigureAwait(false);
            if (presentationResult.IsFailure)
            {
                return DomainResult<(GroupChannel?, SignedGroupChangeBytes?)>.Failure(presentationResult.Error!);
            }

            var baseEpoch = group.CurrentEpoch;
            var mutateResult = mutateAndBuildDelta(group, masterKeyCopy, credentials.LocalBlobKey);
            if (mutateResult.IsFailure)
            {
                return DomainResult<(GroupChannel?, SignedGroupChangeBytes?)>.Failure(mutateResult.Error!);
            }

            if (allowNoOpWhenEpochUnchanged && group.CurrentEpoch == baseEpoch)
            {
                return DomainResult<(GroupChannel?, SignedGroupChangeBytes?)>.Success((group, null));
            }

            var applyResult = await _relayClient.ApplyGroupChangeAsync(
                new ApplyGroupChangeRelayRequest(
                    channelId,
                    group.RelayEndpoint,
                    baseEpoch,
                    presentationResult.Value!.Presentation,
                    mutateResult.Value!),
                ct).ConfigureAwait(false);

            if (applyResult.IsFailure)
            {
                if (applyResult.Error.Code == "EPOCH_CONFLICT" && attempt < MaxEpochConflictRetries - 1)
                {
                    var reconcileResult = await _groupStateSynchronizer.ReconcileFromRelayAsync(
                        channelId, actorId, ct).ConfigureAwait(false);
                    if (reconcileResult.IsFailure)
                    {
                        return DomainResult<(GroupChannel?, SignedGroupChangeBytes?)>.Failure(reconcileResult.Error!);
                    }

                    continue;
                }

                return DomainResult<(GroupChannel?, SignedGroupChangeBytes?)>.Failure(applyResult.Error!);
            }

            signedChange = applyResult.Value!.SignedGroupChange;
            committedEndorsements = applyResult.Value!.GroupSendEndorsements;
            committedServerPublicParams = presentationResult.Value!.ServerPublicParams;
            committedGroup = group;
            committed = true;
        }

        if (!committed || signedChange is null || committedGroup is null)
        {
            return DomainResult<(GroupChannel?, SignedGroupChangeBytes?)>.Failure(
                new DomainError("EPOCH_CONFLICT", "Failed to commit group mutation after epoch conflict retries."));
        }

        credentials.UpdateEpoch(committedGroup.CurrentEpoch);
        await _persistenceUnit.SaveGroupAndCredentialsAsync(committedGroup, credentials, ct).ConfigureAwait(false);
        await TryIngestEndorsementsAsync(
            channelId,
            actorId,
            committedEndorsements,
            committedServerPublicParams,
            ct).ConfigureAwait(false);
        await DrainDomainEventsAsync(committedGroup, ct).ConfigureAwait(false);

        return DomainResult<(GroupChannel?, SignedGroupChangeBytes?)>.Success((committedGroup, signedChange));
    }

    private async Task<DomainResult<DirectChannel>> ValidateInviteeConsentAsync(
        PublicIdentityId inviterId,
        PublicIdentityId inviteeId,
        CancellationToken ct)
    {
        var contact = await _peerContactRepo.GetByPeerIdAsync(inviterId, inviteeId, ct).ConfigureAwait(false);
        if (contact?.TrustLevel == Percolator.Domain.Identities.Model.PeerTrustLevel.Blocked)
        {
            return DomainResult<DirectChannel>.Failure(
                new DomainError("PEER_BLOCKED", "Cannot invite a blocked peer to the group."));
        }

        if (contact is null || contact.State != Percolator.Domain.Identities.Model.ContactState.Active)
        {
            return DomainResult<DirectChannel>.Failure(
                new DomainError("CONTACT_NOT_ACTIVE", "An active, mutually approved contact is required before inviting a peer to a group."));
        }

        var directChannel = await _channelRepo.GetDirectByPeerAsync(inviterId, inviteeId, ct).ConfigureAwait(false);
        if (directChannel is null)
        {
            return DomainResult<DirectChannel>.Failure(
                new DomainError("DIRECT_CHANNEL_REQUIRED", "A pairwise direct channel with the invitee is required."));
        }

        if (directChannel.Status != DirectChannelStatus.Active)
        {
            return DomainResult<DirectChannel>.Failure(
                new DomainError("CHANNEL_NOT_ACTIVE", "Pairwise direct channel must be active before sending a group invitation."));
        }

        return DomainResult<DirectChannel>.Success(directChannel);
    }

    private async Task<DomainResult> SendGroupInvitationPairwiseAsync(
        DirectChannel directChannel,
        PublicIdentityId inviterId,
        PublicIdentityId inviteeId,
        GroupInvitationDto dto,
        CancellationToken ct)
    {
        var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.GroupInvitation, dto);
        var outboundContext = new OutboundPayloadContext(
            directChannel.Id,
            inviterId,
            inviteeId,
            default(DeviceId),
            AppId.Chat,
            envelopeBytes,
            DeliveryRoute.RelayedOneToOne);

        try
        {
            var sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
            if (sendResult.IsFailure)
            {
                _logger.LogWarning(
                    "Group invitation for {InviteeId} failed to send with {ErrorCode}: {ErrorDescription}",
                    inviteeId, sendResult.Error!.Code, sendResult.Error.Description);
            }

            return sendResult;
        }
        finally
        {
            if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(envelopeBytes, out var segment) && segment.Array is not null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(segment.AsSpan());
            }
            if (dto.GroupMasterKey is not null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(dto.GroupMasterKey);
            }
        }
    }

    private async Task FanOutGroupChangeAsync(
        GroupChannel group,
        PublicIdentityId senderId,
        SignedGroupChangeBytes signedChange,
        CancellationToken ct,
        PublicIdentityId? removedMemberId = null)
    {
        var payloadBytes = SteppedPadding.CreatePaddedEnvelopeBytes(
            _serializer,
            ChatPayloadType.GroupChange,
            new GroupChangeDto(group.Id, signedChange.Span.ToArray()));

        var targets = group.ActiveMembers
            .Select(m => m.Id)
            .Where(id => id != senderId)
            .ToList();
        if (removedMemberId is { } removedId && removedId != senderId && !targets.Contains(removedId))
        {
            targets.Add(removedId);
        }

        foreach (var targetId in targets)
        {
            var outboundContext = new OutboundPayloadContext(
                group.Id,
                senderId,
                targetId,
                default(DeviceId),
                AppId.Chat,
                payloadBytes,
                DeliveryRoute.RelayedOneToOne);

            // Best-effort per member account: a failed fan-out send does not roll back the committed mutation.
            var sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
            if (sendResult.IsFailure)
            {
                _logger.LogWarning(
                    "Group change fan-out for group {ChannelId} to {TargetMemberId} failed with {ErrorCode}: {ErrorDescription}",
                    group.Id,
                    targetId,
                    sendResult.Error!.Code,
                    sendResult.Error.Description);
            }
        }
    }

    private async Task TryIngestEndorsementsAsync(
        ChannelId groupId,
        PublicIdentityId localOwnerId,
        GroupSendEndorsementsResponseBytes? endorsements,
        ServerPublicParamsBytes? serverPublicParams,
        CancellationToken ct)
    {
        if (endorsements is null)
        {
            _logger.LogWarning(
                "Group-send endorsement ingestion for group {ChannelId} skipped: relay response carried no endorsement set.",
                groupId);
            return;
        }

        if (serverPublicParams is null)
        {
            _logger.LogWarning(
                "Group-send endorsement ingestion for group {ChannelId} skipped: relay auth server public params were unavailable.",
                groupId);
            return;
        }

        try
        {
            var ingestResult = await _endorsementCoordinator.IngestEndorsementsAsync(
                groupId,
                localOwnerId,
                endorsements,
                serverPublicParams,
                ct).ConfigureAwait(false);
            if (ingestResult.IsFailure)
            {
                _logger.LogWarning(
                    "Group-send endorsement ingestion for group {ChannelId} failed with {ErrorCode}: {ErrorDescription}",
                    groupId,
                    ingestResult.Error!.Code,
                    ingestResult.Error.Description);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Group-send endorsement ingestion for group {ChannelId} failed unexpectedly.",
                groupId);
        }
    }

    private async Task<DomainResult<GroupAuthPresentation>> CreatePresentationAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        GroupMasterKey masterKey,
        CancellationToken ct)
    {
        var credentialResult = await AcquireAuthCredentialAsync(endpoint, ownerIdentityId, ct).ConfigureAwait(false);
        if (credentialResult.IsFailure)
        {
            return DomainResult<GroupAuthPresentation>.Failure(credentialResult.Error);
        }

        var credential = credentialResult.Value!;
        return DomainResult<GroupAuthPresentation>.Success(new GroupAuthPresentation(
            _proofEngine.PresentAuthCredential(
                credential.Credential,
                credential.ServerPublicParams,
                masterKey),
            credential.ServerPublicParams));
    }

    private async Task<DomainResult<CachedAuthCredential>> AcquireAuthCredentialAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        CancellationToken ct)
    {
        var relayEntries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var relayEntry = relayEntries.FirstOrDefault(entry =>
            entry.Endpoint == endpoint &&
            entry.EnabledOwnerIdentityIds.Contains(ownerIdentityId));
        if (relayEntry == null)
        {
            return DomainResult<CachedAuthCredential>.Failure(new DomainError(
                "RELAY_NOT_LINKED",
                $"Identity {ownerIdentityId} is not linked to relay endpoint {endpoint.Value}."));
        }

        var relayIdentityId = relayEntry.RelayIdentityId;

        var unixSeconds = _timeProvider.UtcNow.ToUnixTimeSeconds();
        var redemptionTime = (ulong)(unixSeconds / 86400) * 86400;

        var cached = await _authCredentialStore.GetAsync(relayIdentityId, ownerIdentityId, redemptionTime, ct).ConfigureAwait(false);
        if (cached is not null)
        {
            return DomainResult<CachedAuthCredential>.Success(cached);
        }

        var issuanceResult = await _authCredentialClient.IssueAuthCredentialAsync(
            endpoint, ownerIdentityId, redemptionTime, ct).ConfigureAwait(false);
        if (issuanceResult.IsFailure)
        {
            return DomainResult<CachedAuthCredential>.Failure(issuanceResult.Error);
        }

        var issuance = issuanceResult.Value!;
        var receiveResult = _proofEngine.ReceiveAuthCredential(
            issuance.Response,
            ownerIdentityId,
            redemptionTime,
            issuance.ServerPublicParams);
        if (receiveResult.IsFailure)
        {
            return DomainResult<CachedAuthCredential>.Failure(receiveResult.Error);
        }

        var credential = new CachedAuthCredential(
            issuance.ServerPublicParams,
            receiveResult.Value!,
            redemptionTime);
        await _authCredentialStore.SaveAsync(relayIdentityId, ownerIdentityId, credential, ct).ConfigureAwait(false);
        return DomainResult<CachedAuthCredential>.Success(credential);
    }

    private sealed record GroupAuthPresentation(
        ZkPresentationBytes Presentation,
        ServerPublicParamsBytes ServerPublicParams);

    /// <summary>
    /// Detects member-removal mutations in a signed group change. The signed change is the
    /// serialized <c>GroupChange</c> protobuf envelope (actions + relay server signature);
    /// the mutation kind is read from the embedded actions document. Undecodable input is
    /// treated as non-removal — worst case a stale sender key survives until the next
    /// membership change.
    /// </summary>
    private bool IsRemovalOrUnverifiedMutation(
        SignedGroupChangeBytes signedChange,
        ChannelId channelId,
        IdentityKey? relaySigningKey)
    {
        var actionsResult = relaySigningKey is not null
            ? _wireCodec.VerifyAndDeserializeSignedChangeActions(signedChange, channelId, relaySigningKey, _cryptoEngine)
            : _wireCodec.DeserializeSignedChangeActions(signedChange);

        if (actionsResult.IsFailure)
        {
            _logger.LogWarning(
                "SignedGroupChange failed relay notary verification for channel {ChannelId} ({ErrorCode}); rotating sender key defensively.",
                channelId,
                actionsResult.Error!.Code);
            return true;
        }

        return actionsResult.Value!.MutationKind == GroupLedgerMutationKind.DeleteMember;
    }

    private async Task DrainDomainEventsAsync(GroupChannel group, CancellationToken ct)
    {
        try
        {
            foreach (var domainEvt in group.DomainEvents)
            {
                var appEvt = domainEvt.ToApplicationEvent();
                if (appEvt is not null)
                {
                    await _eventPublisher.PublishAsync(appEvt, ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            group.ClearDomainEvents();
        }
    }
}
