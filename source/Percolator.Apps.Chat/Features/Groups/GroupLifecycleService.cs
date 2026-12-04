using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Ingress;
using Percolator.Application.Ports;
using Percolator.Application.Sessions;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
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
    private readonly IRatchetSessionRepository _ratchetSessionRepo;
    private readonly IPreKeyBundleProvider _preKeyBundleProvider;
    private readonly IHandshakeService _handshakeService;
    private readonly IIdentityProfileRepository _identityProfileRepo;
    private readonly IUnknownGroupMessageCacheRepository _unknownGroupCache;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly IPeerContactRepository _peerContactRepo;
    private readonly IGroupWireCodec _wireCodec;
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
        IRatchetSessionRepository ratchetSessionRepo,
        IPreKeyBundleProvider preKeyBundleProvider,
        IHandshakeService handshakeService,
        IIdentityProfileRepository identityProfileRepo,
        IUnknownGroupMessageCacheRepository unknownGroupCache,
        IDateTimeProvider timeProvider,
        IEventPublisher eventPublisher,
        ILocalDeviceContext localDeviceContext,
        IPeerContactRepository peerContactRepo,
        IGroupWireCodec wireCodec,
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
        _ratchetSessionRepo = ratchetSessionRepo ?? throw new ArgumentNullException(nameof(ratchetSessionRepo));
        _preKeyBundleProvider = preKeyBundleProvider ?? throw new ArgumentNullException(nameof(preKeyBundleProvider));
        _handshakeService = handshakeService ?? throw new ArgumentNullException(nameof(handshakeService));
        _identityProfileRepo = identityProfileRepo ?? throw new ArgumentNullException(nameof(identityProfileRepo));
        _unknownGroupCache = unknownGroupCache ?? throw new ArgumentNullException(nameof(unknownGroupCache));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _peerContactRepo = peerContactRepo ?? throw new ArgumentNullException(nameof(peerContactRepo));
        _wireCodec = wireCodec ?? throw new ArgumentNullException(nameof(wireCodec));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask<DomainResult<ChannelId>> CreateGroupAsync(CreateGroupCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.Title))
        {
            return DomainResult<ChannelId>.Failure(new DomainError("INVALID_NAME", "Group title cannot be empty."));
        }

        // 1. Key material generation/derivation via the ZKGroup crypto port.
        var material = _zkGroupCrypto.GenerateGroupMaterial();
        var authMac = _zkGroupCrypto.DeriveAuthCredentialMac(material.MasterKey, command.CreatorId);

        var channelId = ChannelId.New();
        var genesisResult = GroupChannel.CreateGenesis(
            channelId,
            command.CreatorId,
            command.Title,
            _timeProvider,
            command.Relay,
            initialInvitees: command.Invitees);
        if (genesisResult.IsFailure)
        {
            return DomainResult<ChannelId>.Failure(genesisResult.Error);
        }

        var group = genesisResult.Value!;

        var credentialsResult = GroupCredentials.CreateGenesis(
            channelId,
            material.MasterKey,
            material.PublicParams,
            authMac,
            material.BlobKey);
        if (credentialsResult.IsFailure)
        {
            return DomainResult<ChannelId>.Failure(credentialsResult.Error);
        }

        // 2. Commit genesis roster to the relay at revision 0.
        var blob = _wireCodec.EncryptRoster(group, material.BlobKey, EpochNumber.Genesis);
        var presentation = GenerateReadPresentation(channelId, EpochNumber.Genesis, material.MasterKey, authMac);

        var createResult = await _relayClient.CreateGroupAsync(
            new CreateGroupRelayRequest(channelId, command.Relay, material.PublicParams, presentation, blob),
            ct).ConfigureAwait(false);
        if (createResult.IsFailure)
        {
            return DomainResult<ChannelId>.Failure(createResult.Error);
        }

        // 3. Persist local state only after relay commit succeeds.
        await _channelRepo.SaveGroupAsync(group, ct).ConfigureAwait(false);
        await _credentialsRepo.SaveAsync(credentialsResult.Value!, ct).ConfigureAwait(false);
        await DrainDomainEventsAsync(group, ct).ConfigureAwait(false);

        // 4. Send invitations over pairwise channels. Zero SKDMs are distributed.
        // Best-effort per invitee: the group is already committed on the relay and persisted
        // locally, so a failed session or send must not fail creation (a retry would duplicate
        // the relay group). Undelivered invitations can be re-sent when the inviter retries.
        ulong expiresAtUnixMs = (ulong)(_timeProvider.UtcNow + InvitationTtl).ToUnixTimeMilliseconds();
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

            var inviteeDevices = await PairwiseSessionEstablishment.ResolveRecipientDevicesAsync(
                _peerContactRepo, command.CreatorId, invitee, ct).ConfigureAwait(false);
            foreach (var inviteeDevice in inviteeDevices)
            {
                var sessionEnsure = await EnsurePairwiseSessionAsync(command.CreatorId, invitee, inviteeDevice, command.Relay, ct).ConfigureAwait(false);
                if (sessionEnsure.IsFailure)
                {
                    _logger.LogWarning(
                        "Group invitation for {InviteeId} device {DeviceId} skipped: pairwise session establishment failed with {ErrorCode}.",
                        invitee, inviteeDevice.Value, sessionEnsure.Error!.Code);
                    continue;
                }

                var dto = new GroupInvitationDto(
                    InvitationId.New(),
                    channelId,
                    command.Title,
                    command.CreatorId,
                    command.Relay.Value,
                    expiresAtUnixMs,
                    Members: command.Invitees,
                    GroupMasterKey: material.MasterKey.Span.ToArray(),
                    ZkGroupPublicParams: material.PublicParams.Span.ToArray(),
                    Revision: 0);

                var envelopeBytes = SteppedPadding.CreatePaddedEnvelopeBytes(_serializer, ChatPayloadType.GroupInvitation, dto);
                var outboundContext = new OutboundPayloadContext(
                    directChannel.Id,
                    command.CreatorId,
                    invitee,
                    inviteeDevice,
                    AppId.Chat,
                    envelopeBytes,
                    DeliveryRoute.RelayedOneToOne);

                var sendResult = await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
                if (sendResult.IsFailure)
                {
                    _logger.LogWarning(
                        "Group invitation for {InviteeId} device {DeviceId} failed to send with {ErrorCode}: {ErrorDescription}",
                        invitee, inviteeDevice.Value, sendResult.Error!.Code, sendResult.Error.Description);
                }
            }
        }

        return DomainResult<ChannelId>.Success(channelId);
    }

    public async ValueTask<DomainResult> AcceptGroupInvitationAsync(AcceptGroupInvitationCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var invitation = await _invitationRepo.GetByIdAsync(command.InvitationId, ct).ConfigureAwait(false);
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

        using var masterKey = GroupMasterKey.FromSpan(invitation.GroupMasterKey);
        var authMac = _zkGroupCrypto.DeriveAuthCredentialMac(masterKey, command.AccepterId);
        using var blobKey = _zkGroupCrypto.DeriveBlobKey(masterKey);
        var relayEndpoint = RelayEndpoint.Parse(invitation.RelayEndpoint);

        SignedGroupChangeBytes? signedChange = null;
        GroupChannel? committedGroup = null;
        GroupStateRelaySnapshot? committedSnapshot = null;

        for (var attempt = 0; attempt < MaxEpochConflictRetries; attempt++)
        {
            // Fetch current relay state with the invitee's membership presentation.
            var epochGuess = new EpochNumber(committedSnapshot?.Revision.Value ?? invitation.Revision);
            var readPresentation = GenerateReadPresentation(invitation.TargetGroupChannelId, epochGuess, masterKey, authMac, ZkProofClass.PendingMember);
            var fetchResult = await _relayClient.FetchGroupStateAsync(
                invitation.TargetGroupChannelId, relayEndpoint, readPresentation, ct).ConfigureAwait(false);
            if (fetchResult.IsFailure)
            {
                return DomainResult.Failure(fetchResult.Error);
            }

            var snapshot = fetchResult.Value!;
            committedSnapshot = snapshot;

            var rosterResult = _wireCodec.DecryptRoster(
                snapshot.EncryptedStateBlob, blobKey, invitation.TargetGroupChannelId, snapshot.Revision);
            if (rosterResult.IsFailure)
            {
                return DomainResult.Failure(rosterResult.Error);
            }

            var (title, entries) = rosterResult.Value;
            var members = BuildMembersFromRoster(entries, invitation.InviterId, _timeProvider);
            var group = GroupChannel.Rehydrate(
                invitation.TargetGroupChannelId,
                title,
                snapshot.Revision,
                _timeProvider.UtcNow,
                _timeProvider.UtcNow,
                members,
                payloads: null,
                relayEndpoint);

            // Invitee self-promotion; no inviter involvement required (session-flow §7.2).
            var promoteResult = group.PromotePendingMember(command.AccepterId, _timeProvider);
            if (promoteResult.IsFailure)
            {
                return DomainResult.Failure(promoteResult.Error);
            }

            var newBlob = _wireCodec.EncryptRoster(group, blobKey, group.CurrentEpoch);
            var actions = _wireCodec.SerializeChangeActions(
                GroupLedgerMutationKind.PromotePending, snapshot.Revision);
            var mutationPresentation = GenerateMutationPresentation(newBlob, GroupLedgerMutationKind.PromotePending, snapshot.Revision, masterKey, authMac);

            var applyResult = await _relayClient.ApplyGroupChangeAsync(
                new ApplyGroupChangeRelayRequest(
                    invitation.TargetGroupChannelId,
                    relayEndpoint,
                    snapshot.Revision,
                    mutationPresentation,
                    newBlob,
                    actions),
                ct).ConfigureAwait(false);

            if (applyResult.IsFailure)
            {
                if (applyResult.Error.Code == "EPOCH_CONFLICT" && attempt < MaxEpochConflictRetries - 1)
                {
                    continue;
                }

                return DomainResult.Failure(applyResult.Error);
            }

            signedChange = applyResult.Value!.SignedGroupChange;
            committedGroup = group;
            break;
        }

        if (committedGroup is null || signedChange is null)
        {
            return DomainResult.Failure(new DomainError("EPOCH_CONFLICT", "Failed to commit self-promotion after epoch conflict retries."));
        }

        // Only after relay commit succeeds: mark accepted, persist local state.
        var acceptResult = invitation.Accept(nowMs);
        if (acceptResult.IsFailure)
        {
            return acceptResult;
        }

        await _invitationRepo.UpdateAsync(invitation, ct).ConfigureAwait(false);
        await _channelRepo.SaveGroupAsync(committedGroup, ct).ConfigureAwait(false);

        var credentials = new GroupCredentials(
            invitation.TargetGroupChannelId,
            GroupMasterKey.FromSpan(invitation.GroupMasterKey),
            ZkGroupPublicParams.FromSpan(invitation.ZkGroupPublicParams),
            authMac,
            _zkGroupCrypto.DeriveBlobKey(GroupMasterKey.FromSpan(invitation.GroupMasterKey)),
            committedGroup.CurrentEpoch);
        await _credentialsRepo.SaveAsync(credentials, ct).ConfigureAwait(false);

        await DrainDomainEventsAsync(committedGroup, ct).ConfigureAwait(false);
        await FanOutGroupChangeAsync(committedGroup, command.AccepterId, signedChange, ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> DeclineGroupInvitationAsync(DeclineGroupInvitationCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var invitation = await _invitationRepo.GetByIdAsync(command.InvitationId, ct).ConfigureAwait(false);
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
        var authMac = _zkGroupCrypto.DeriveAuthCredentialMac(masterKey, command.DeclinerId);
        using var blobKey = _zkGroupCrypto.DeriveBlobKey(masterKey);
        var relayEndpoint = RelayEndpoint.Parse(invitation.RelayEndpoint);

        var committed = false;
        for (var attempt = 0; attempt < MaxEpochConflictRetries && !committed; attempt++)
        {
            var epochGuess = new EpochNumber(invitation.Revision);
            var readPresentation = GenerateReadPresentation(invitation.TargetGroupChannelId, epochGuess, masterKey, authMac, ZkProofClass.PendingMember);
            var fetchResult = await _relayClient.FetchGroupStateAsync(
                invitation.TargetGroupChannelId, relayEndpoint, readPresentation, ct).ConfigureAwait(false);
            if (fetchResult.IsFailure)
            {
                return DomainResult.Failure(fetchResult.Error);
            }

            var snapshot = fetchResult.Value!;
            var rosterResult = _wireCodec.DecryptRoster(
                snapshot.EncryptedStateBlob, blobKey, invitation.TargetGroupChannelId, snapshot.Revision);
            if (rosterResult.IsFailure)
            {
                return DomainResult.Failure(rosterResult.Error);
            }

            var (title, entries) = rosterResult.Value;
            var members = BuildMembersFromRoster(entries, invitation.InviterId, _timeProvider);
            var group = GroupChannel.Rehydrate(
                invitation.TargetGroupChannelId,
                title,
                snapshot.Revision,
                _timeProvider.UtcNow,
                _timeProvider.UtcNow,
                members,
                payloads: null,
                relayEndpoint);

            // Self-decline; the DeletePending mutation drops the decliner from the relay roster.
            var declineResult = group.DeclineInvitation(command.DeclinerId, _timeProvider);
            if (declineResult.IsFailure)
            {
                return DomainResult.Failure(declineResult.Error);
            }

            var newBlob = _wireCodec.EncryptRoster(group, blobKey, group.CurrentEpoch);
            var actions = _wireCodec.SerializeChangeActions(
                GroupLedgerMutationKind.DeletePending, snapshot.Revision);
            var mutationPresentation = GenerateMutationPresentation(newBlob, GroupLedgerMutationKind.DeletePending, snapshot.Revision, masterKey, authMac);

            var applyResult = await _relayClient.ApplyGroupChangeAsync(
                new ApplyGroupChangeRelayRequest(
                    invitation.TargetGroupChannelId,
                    relayEndpoint,
                    snapshot.Revision,
                    mutationPresentation,
                    newBlob,
                    actions),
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

        var credentials = await _credentialsRepo.GetAsync(command.ChannelId, ct).ConfigureAwait(false);
        if (credentials is null || credentials.LocalBlobKey is null)
        {
            return DomainResult.Failure(new DomainError("CREDENTIALS_NOT_FOUND", "Group credentials or relay endpoint missing."));
        }

        var authMac = credentials.AuthCredentialMac;
        using var masterKeyCopy = GroupMasterKey.FromSpan(credentials.MasterKey.Span);

        GroupChannel? committedGroup = null;
        SignedGroupChangeBytes? signedChange = null;
        var committed = false;

        for (var attempt = 0; attempt < MaxEpochConflictRetries && !committed; attempt++)
        {
            // Always operate on freshly loaded committed state — never reuse a dirty aggregate.
            // Failed attempts leave no uncommitted mutations or domain events behind.
            var group = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct).ConfigureAwait(false);
            if (group is null)
            {
                return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Group channel was not found."));
            }

            if (group.RelayEndpoint is null)
            {
                return DomainResult.Failure(new DomainError("CREDENTIALS_NOT_FOUND", "Group credentials or relay endpoint missing."));
            }

            // Validate (and tentatively apply) removal through the domain aggregate —
            // includes the last-admin guard. Local persistence happens only after relay commit.
            var baseEpoch = group.CurrentEpoch;
            var removeResult = group.RemoveMember(command.ActorId, command.TargetMemberId, _timeProvider);
            if (removeResult.IsFailure)
            {
                return removeResult;
            }

            var newBlob = _wireCodec.EncryptRoster(group, credentials.LocalBlobKey, group.CurrentEpoch);
            var actions = _wireCodec.SerializeChangeActions(
                GroupLedgerMutationKind.DeleteMember, baseEpoch);
            var mutationPresentation = GenerateMutationPresentation(newBlob, GroupLedgerMutationKind.DeleteMember, baseEpoch, masterKeyCopy, authMac);

            var applyResult = await _relayClient.ApplyGroupChangeAsync(
                new ApplyGroupChangeRelayRequest(
                    command.ChannelId,
                    group.RelayEndpoint,
                    baseEpoch,
                    mutationPresentation,
                    newBlob,
                    actions),
                ct).ConfigureAwait(false);

            if (applyResult.IsFailure)
            {
                if (applyResult.Error.Code == "EPOCH_CONFLICT" && attempt < MaxEpochConflictRetries - 1)
                {
                    // Discard the dirty instance; reconcile the committed aggregate against relay truth.
                    var reconcileResult = await ReconcileCommittedStateFromRelayAsync(command.ChannelId, credentials, masterKeyCopy, authMac, ct).ConfigureAwait(false);
                    if (reconcileResult.IsFailure)
                    {
                        return reconcileResult;
                    }

                    continue;
                }

                return DomainResult.Failure(applyResult.Error);
            }

            signedChange = applyResult.Value!.SignedGroupChange;
            committedGroup = group;
            committed = true;
        }

        if (!committed || signedChange is null || committedGroup is null)
        {
            return DomainResult.Failure(new DomainError("EPOCH_CONFLICT", "Failed to commit member removal after epoch conflict retries."));
        }

        // Only after relay commit succeeds: persist, invalidate sender-key state, fan out.
        await _channelRepo.SaveGroupAsync(committedGroup, ct).ConfigureAwait(false);
        await DrainDomainEventsAsync(committedGroup, ct).ConfigureAwait(false);

        await _keyDistributionService.InvalidateSenderKeyAsync(command.ChannelId, command.ActorId, ct).ConfigureAwait(false);
        await FanOutGroupChangeAsync(committedGroup, command.ActorId, signedChange, ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> RenameGroupAsync(RenameGroupCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var credentials = await _credentialsRepo.GetAsync(command.ChannelId, ct).ConfigureAwait(false);
        if (credentials is null || credentials.LocalBlobKey is null)
        {
            return DomainResult.Failure(new DomainError("CREDENTIALS_NOT_FOUND", "Group credentials or relay endpoint missing."));
        }

        var authMac = credentials.AuthCredentialMac;
        using var masterKeyCopy = GroupMasterKey.FromSpan(credentials.MasterKey.Span);

        GroupChannel? committedGroup = null;
        SignedGroupChangeBytes? signedChange = null;
        var committed = false;

        for (var attempt = 0; attempt < MaxEpochConflictRetries && !committed; attempt++)
        {
            // Always operate on freshly loaded committed state — never reuse a dirty aggregate.
            // Failed attempts leave no uncommitted mutations or domain events behind.
            var group = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct).ConfigureAwait(false);
            if (group is null)
            {
                return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Group channel was not found."));
            }

            if (group.RelayEndpoint is null)
            {
                return DomainResult.Failure(new DomainError("CREDENTIALS_NOT_FOUND", "Group credentials or relay endpoint missing."));
            }

            var baseEpoch = group.CurrentEpoch;
            var renameResult = group.RenameGroup(command.ActorId, command.NewTitle, _timeProvider);
            if (renameResult.IsFailure)
            {
                return renameResult;
            }

            if (group.CurrentEpoch == baseEpoch)
            {
                // No-op rename against committed state; nothing to commit.
                return DomainResult.Success();
            }

            var newBlob = _wireCodec.EncryptRoster(group, credentials.LocalBlobKey, group.CurrentEpoch);
            var actions = _wireCodec.SerializeChangeActions(
                GroupLedgerMutationKind.ModifyTitle, baseEpoch);
            var mutationPresentation = GenerateMutationPresentation(newBlob, GroupLedgerMutationKind.ModifyTitle, baseEpoch, masterKeyCopy, authMac);

            var applyResult = await _relayClient.ApplyGroupChangeAsync(
                new ApplyGroupChangeRelayRequest(
                    command.ChannelId,
                    group.RelayEndpoint,
                    baseEpoch,
                    mutationPresentation,
                    newBlob,
                    actions),
                ct).ConfigureAwait(false);

            if (applyResult.IsFailure)
            {
                if (applyResult.Error.Code == "EPOCH_CONFLICT" && attempt < MaxEpochConflictRetries - 1)
                {
                    // Discard the dirty instance; reconcile the committed aggregate against relay truth.
                    var reconcileResult = await ReconcileCommittedStateFromRelayAsync(command.ChannelId, credentials, masterKeyCopy, authMac, ct).ConfigureAwait(false);
                    if (reconcileResult.IsFailure)
                    {
                        return reconcileResult;
                    }

                    continue;
                }

                return DomainResult.Failure(applyResult.Error);
            }

            signedChange = applyResult.Value!.SignedGroupChange;
            committedGroup = group;
            committed = true;
        }

        if (!committed || signedChange is null || committedGroup is null)
        {
            return DomainResult.Failure(new DomainError("EPOCH_CONFLICT", "Failed to commit rename after epoch conflict retries."));
        }

        await _channelRepo.SaveGroupAsync(committedGroup, ct).ConfigureAwait(false);
        await DrainDomainEventsAsync(committedGroup, ct).ConfigureAwait(false);
        await FanOutGroupChangeAsync(committedGroup, command.ActorId, signedChange, ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> ApplyInboundGroupChangeAsync(ApplyInboundGroupChangeCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var group = await _channelRepo.GetGroupByIdAsync(command.ChannelId, ct).ConfigureAwait(false);
        if (group is null)
        {
            // Not a local group (or not yet accepted); nothing to reconcile.
            return DomainResult.Success();
        }

        var credentials = await _credentialsRepo.GetAsync(command.ChannelId, ct).ConfigureAwait(false);
        if (credentials is null || credentials.LocalBlobKey is null || group.RelayEndpoint is null)
        {
            return DomainResult.Failure(new DomainError("CREDENTIALS_NOT_FOUND", "Group credentials or relay endpoint missing."));
        }

        var authMac = credentials.AuthCredentialMac;
        using var masterKeyCopy = GroupMasterKey.FromSpan(credentials.MasterKey.Span);

        var reconcileResult = await ReconcileFromRelayAsync(group, credentials, masterKeyCopy, authMac, ct).ConfigureAwait(false);
        if (reconcileResult.IsFailure)
        {
            return reconcileResult;
        }

        await _channelRepo.SaveGroupAsync(group, ct).ConfigureAwait(false);
        await DrainDomainEventsAsync(group, ct).ConfigureAwait(false);

        // If a member was removed, sender-key state must be invalidated for lazy rotation.
        if (IsRemovalMutation(command.SignedGroupChange))
        {
            await _keyDistributionService.InvalidateSenderKeyAsync(command.ChannelId, command.LocalMemberId, ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    public async ValueTask<DomainResult> ExpireStaleInvitationsAsync(CancellationToken ct = default)
    {
        // Expire inbound pending invitations past their TTL.
        var pendingInvitations = await _invitationRepo.GetAllPendingAsync(ct).ConfigureAwait(false);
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
    private async Task<DomainResult> ReconcileCommittedStateFromRelayAsync(
        ChannelId channelId,
        GroupCredentials credentials,
        GroupMasterKey masterKey,
        AuthCredentialMacBytes authMac,
        CancellationToken ct)
    {
        var committedGroup = await _channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
        if (committedGroup is null || committedGroup.RelayEndpoint is null)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Group channel was not found."));
        }

        var readPresentation = GenerateReadPresentation(channelId, committedGroup.CurrentEpoch, masterKey, authMac);
        var fetchResult = await _relayClient.FetchGroupStateAsync(
            channelId, committedGroup.RelayEndpoint, readPresentation, ct).ConfigureAwait(false);
        if (fetchResult.IsFailure)
        {
            return DomainResult.Failure(fetchResult.Error);
        }

        var snapshot = fetchResult.Value!;
        if (snapshot.Revision.Value <= committedGroup.CurrentEpoch.Value)
        {
            // Committed state is already current; nothing to rebase. This check is accurate
            // because the loaded aggregate only ever represents committed (non-tentative) state.
            return DomainResult.Success();
        }

        var rosterResult = _wireCodec.DecryptRoster(
            snapshot.EncryptedStateBlob, credentials.LocalBlobKey!, channelId, snapshot.Revision);
        if (rosterResult.IsFailure)
        {
            return DomainResult.Failure(rosterResult.Error);
        }

        var (title, entries) = rosterResult.Value;
        var members = BuildMembersFromRoster(entries, committedGroup.Members.FirstOrDefault()?.Id ?? default, _timeProvider);
        var rebaseResult = committedGroup.Rebase(snapshot.Revision, members, _timeProvider, title);
        if (rebaseResult.IsFailure)
        {
            return rebaseResult;
        }

        credentials.UpdateEpoch(snapshot.Revision);
        await _credentialsRepo.SaveAsync(credentials, ct).ConfigureAwait(false);
        await _channelRepo.SaveGroupAsync(committedGroup, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    private async Task<DomainResult> ReconcileFromRelayAsync(
        GroupChannel group,
        GroupCredentials credentials,
        GroupMasterKey masterKey,
        AuthCredentialMacBytes authMac,
        CancellationToken ct)
    {
        var readPresentation = GenerateReadPresentation(group.Id, group.CurrentEpoch, masterKey, authMac);
        var fetchResult = await _relayClient.FetchGroupStateAsync(
            group.Id, group.RelayEndpoint!, readPresentation, ct).ConfigureAwait(false);
        if (fetchResult.IsFailure)
        {
            return DomainResult.Failure(fetchResult.Error);
        }

        var snapshot = fetchResult.Value!;
        if (snapshot.Revision.Value <= group.CurrentEpoch.Value)
        {
            return DomainResult.Success();
        }

        var rosterResult = _wireCodec.DecryptRoster(
            snapshot.EncryptedStateBlob, credentials.LocalBlobKey!, group.Id, snapshot.Revision);
        if (rosterResult.IsFailure)
        {
            return DomainResult.Failure(rosterResult.Error);
        }

        var (title, entries) = rosterResult.Value;
        var members = BuildMembersFromRoster(entries, group.Members.FirstOrDefault()?.Id ?? default, _timeProvider);
        var rebaseResult = group.Rebase(snapshot.Revision, members, _timeProvider, title);
        if (rebaseResult.IsFailure)
        {
            return rebaseResult;
        }

        credentials.UpdateEpoch(snapshot.Revision);
        await _credentialsRepo.SaveAsync(credentials, ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    private async Task FanOutGroupChangeAsync(
        GroupChannel group,
        PublicIdentityId senderId,
        SignedGroupChangeBytes signedChange,
        CancellationToken ct)
    {
        var payloadBytes = SteppedPadding.CreatePaddedEnvelopeBytes(
            _serializer,
            ChatPayloadType.GroupChange,
            new GroupChangeDto(group.Id, signedChange.Span.ToArray()));

        foreach (var member in group.ActiveMembers)
        {
            if (member.Id == senderId)
            {
                continue;
            }

            var memberDevices = await PairwiseSessionEstablishment.ResolveRecipientDevicesAsync(
                _peerContactRepo, senderId, member.Id, ct).ConfigureAwait(false);
            foreach (var memberDevice in memberDevices)
            {
                var outboundContext = new OutboundPayloadContext(
                    group.Id,
                    senderId,
                    member.Id,
                    memberDevice,
                    AppId.Chat,
                    payloadBytes,
                    DeliveryRoute.RelayedOneToOne);

                // Best-effort per member device: a failed fan-out send does not roll back the committed mutation.
                await _payloadSender.SendPayloadAsync(outboundContext, ct).ConfigureAwait(false);
            }
        }
    }

    private Task<DomainResult> EnsurePairwiseSessionAsync(
        PublicIdentityId ownerId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        RelayEndpoint relayEndpoint,
        CancellationToken ct)
    {
        return PairwiseSessionEstablishment.EnsureSessionAsync(
            ownerId, _localDeviceContext.LocalDeviceId, remotePeerId, remoteDeviceId, relayEndpoint, _ratchetSessionRepo, _preKeyBundleProvider, _handshakeService, ct);
    }

    private ZkPresentationBytes GenerateReadPresentation(
        ChannelId channelId,
        EpochNumber epoch,
        GroupMasterKey masterKey,
        AuthCredentialMacBytes authMac,
        ZkProofClass proofClass = ZkProofClass.ActiveMember)
    {
        Span<byte> challenge = stackalloc byte[32];
        RelayGroupLedger.ComputeReadChallenge(channelId, epoch, challenge);
        return _proofEngine.GenerateGroupPresentation(epoch.Value, challenge, masterKey.Span, authMac.Span, proofClass);
    }

    private ZkPresentationBytes GenerateMutationPresentation(
        EncryptedEntriesBlob newBlob,
        GroupLedgerMutationKind kind,
        EpochNumber baseEpoch,
        GroupMasterKey masterKey,
        AuthCredentialMacBytes authMac)
    {
        Span<byte> challenge = stackalloc byte[32];
        RelayGroupLedger.ComputeMutationChallenge(newBlob, kind, challenge);
        return _proofEngine.GenerateGroupPresentation(baseEpoch.Value, challenge, masterKey.Span, authMac.Span, kind.RequiredProofClass());
    }

    private static IReadOnlyList<ChannelMember> BuildMembersFromRoster(
        IReadOnlyList<RosterEntry> entries,
        PublicIdentityId fallbackInviterId,
        IDateTimeProvider timeProvider)
    {
        var members = new List<ChannelMember>();
        foreach (var entry in entries)
        {
            // JoinedAtEpoch is not recoverable from the relay roster projection; Genesis is a
            // placeholder. The epoch is informational only — authorization depends on IsActive.
            MembershipState? state = entry.MembershipStatus switch
            {
                RosterMembershipStatus.Active => new MembershipState.Active(EpochNumber.Genesis, timeProvider.UtcNow),
                RosterMembershipStatus.Invited => new MembershipState.Invited(
                    entry.InvitedBy ?? fallbackInviterId,
                    timeProvider.UtcNow),
                _ => null
            };

            if (state is not null)
            {
                members.Add(new ChannelMember(entry.MemberId, entry.Role, state));
            }
        }

        return members;
    }

    /// <summary>
    /// Detects member-removal mutations in a signed group change. The signed change is the
    /// serialized <c>GroupChange</c> protobuf envelope (actions + relay server signature);
    /// the mutation kind is read from the embedded actions document. Undecodable input is
    /// treated as non-removal — worst case a stale sender key survives until the next
    /// membership change.
    /// </summary>
    private bool IsRemovalMutation(SignedGroupChangeBytes signedChange)
    {
        var actionsResult = _wireCodec.DeserializeSignedChangeActions(signedChange);
        return actionsResult.IsSuccess &&
               actionsResult.Value!.MutationKind == GroupLedgerMutationKind.DeleteMember;
    }

    private async Task DrainDomainEventsAsync(GroupChannel group, CancellationToken ct)
    {
        try
        {
            foreach (var domainEvt in group.DomainEvents)
            {
                if (domainEvt is IApplicationEvent appEvt)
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
