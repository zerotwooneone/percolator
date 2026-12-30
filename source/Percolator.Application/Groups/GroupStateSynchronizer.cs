using Microsoft.Extensions.Logging;
using Percolator.Application.Connections.Events;
using Percolator.Application.Ports;
using Percolator.Application.Services;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk.Events;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Groups;

public sealed class GroupStateSynchronizer : IGroupStateSynchronizer
{
    private readonly IChannelRepository _channelRepo;
    private readonly IGroupCredentialsRepository _credentialsRepo;
    private readonly IAnonymousGroupRelayClient _relayClient;
    private readonly IGroupWireCodec _wireCodec;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IAuthCredentialStore _authCredentialStore;
    private readonly IRelayAuthCredentialClient _authCredentialClient;
    private readonly IZkProofEngine _proofEngine;
    private readonly IZkGroupCryptoOperations _zkGroupCrypto;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly GroupSendEndorsementCoordinator _endorsementCoordinator;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IEventPublisher _eventPublisher;
    private readonly IChannelLockService _channelLockService;
    private readonly IGroupStatePersistenceUnit _persistenceUnit;
    private readonly IPeerIdentityKeyPinStore _identityKeyPinStore;
    private readonly ILogger<GroupStateSynchronizer> _logger;

    public GroupStateSynchronizer(
        IChannelRepository channelRepo,
        IGroupCredentialsRepository credentialsRepo,
        IAnonymousGroupRelayClient relayClient,
        IGroupWireCodec wireCodec,
        IRelayDirectory relayDirectory,
        IAuthCredentialStore authCredentialStore,
        IRelayAuthCredentialClient authCredentialClient,
        IZkProofEngine proofEngine,
        IZkGroupCryptoOperations zkGroupCrypto,
        ICryptoEngine cryptoEngine,
        GroupSendEndorsementCoordinator endorsementCoordinator,
        IDateTimeProvider timeProvider,
        IEventPublisher eventPublisher,
        IChannelLockService channelLockService,
        IGroupStatePersistenceUnit persistenceUnit,
        IPeerIdentityKeyPinStore identityKeyPinStore,
        ILogger<GroupStateSynchronizer> logger)
    {
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _credentialsRepo = credentialsRepo ?? throw new ArgumentNullException(nameof(credentialsRepo));
        _relayClient = relayClient ?? throw new ArgumentNullException(nameof(relayClient));
        _wireCodec = wireCodec ?? throw new ArgumentNullException(nameof(wireCodec));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _authCredentialStore = authCredentialStore ?? throw new ArgumentNullException(nameof(authCredentialStore));
        _authCredentialClient = authCredentialClient ?? throw new ArgumentNullException(nameof(authCredentialClient));
        _proofEngine = proofEngine ?? throw new ArgumentNullException(nameof(proofEngine));
        _zkGroupCrypto = zkGroupCrypto ?? throw new ArgumentNullException(nameof(zkGroupCrypto));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _endorsementCoordinator = endorsementCoordinator ?? throw new ArgumentNullException(nameof(endorsementCoordinator));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _channelLockService = channelLockService ?? throw new ArgumentNullException(nameof(channelLockService));
        _persistenceUnit = persistenceUnit ?? throw new ArgumentNullException(nameof(persistenceUnit));
        _identityKeyPinStore = identityKeyPinStore ?? throw new ArgumentNullException(nameof(identityKeyPinStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask<DomainResult> ReconcileFromRelayAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        CancellationToken ct = default)
    {
        GroupChannel? group = null;
        DomainResult Fail(string stage, DomainError error)
        {
            _logger.LogWarning(
                "Group reconcile failed for channel {ChannelId} (owner {OwnerId}, epoch {Epoch}, stage {Stage}): {ErrorCode} - {ErrorDescription}",
                channelId, localOwnerId, group?.CurrentEpoch, stage, error.Code, error.Description);
            return DomainResult.Failure(error);
        }

        group = await _channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
        if (group is null)
        {
            return Fail("load-channel", new DomainError(DomainErrorCodes.ChannelNotFound, "Group channel was not found."));
        }

        // Self already converged off the roster — the relay is authoritative for
        // membership; there is nothing to reconcile for a persona that is no
        // longer a member of the group.
        if (group.Members.All(m => m.Id != localOwnerId))
        {
            return DomainResult.Success();
        }

        var credentials = await _credentialsRepo.GetAsync(channelId, ct).ConfigureAwait(false);
        if (credentials is null || credentials.LocalBlobKey is null || group.RelayEndpoint is null)
        {
            return Fail("load-credentials", new DomainError(DomainErrorCodes.CredentialsNotFound, "Group credentials or relay endpoint missing."));
        }

        var credentialResult = await AcquireAuthCredentialAsync(group.RelayEndpoint, localOwnerId, ct).ConfigureAwait(false);
        if (credentialResult.IsFailure)
        {
            return Fail("acquire-credential", credentialResult.Error!);
        }

        var cachedCredential = credentialResult.Value!;
        using var masterKeyCopy = GroupMasterKey.FromSpan(credentials.MasterKey.Span);
        var presentation = _proofEngine.PresentAuthCredential(
            cachedCredential.Credential,
            cachedCredential.ServerPublicParams,
            masterKeyCopy);

        var fetchResult = await _relayClient.FetchGroupStateAsync(
            channelId, group.RelayEndpoint, presentation, ct).ConfigureAwait(false);

        if (fetchResult.IsFailure && fetchResult.Error!.Code == DomainErrorCodes.InvalidZkProof)
        {
            // A rejected presentation can mean a stale cached credential rather than
            // eviction — retry once with a freshly issued credential before treating
            // the denial as roster-authoritative. A refresh failure is transient:
            // surface it for the next reconcile tick rather than self-evicting on
            // an unverified denial.
            var refreshedResult = await IssueFreshAuthCredentialAsync(group.RelayEndpoint, localOwnerId, ct).ConfigureAwait(false);
            if (refreshedResult.IsFailure)
            {
                return Fail("refresh-auth-credential", refreshedResult.Error!);
            }

            cachedCredential = refreshedResult.Value!;
            using var retryMasterKeyCopy = GroupMasterKey.FromSpan(credentials.MasterKey.Span);
            presentation = _proofEngine.PresentAuthCredential(
                cachedCredential.Credential,
                cachedCredential.ServerPublicParams,
                retryMasterKeyCopy);
            fetchResult = await _relayClient.FetchGroupStateAsync(
                channelId, group.RelayEndpoint, presentation, ct).ConfigureAwait(false);
        }

        if (fetchResult.IsFailure)
        {
            if (fetchResult.Error!.Code == DomainErrorCodes.InvalidZkProof)
            {
                // A rejected membership presentation with a fresh credential means the
                // relay no longer counts this persona on the roster (e.g. the eviction
                // notify we are applying removed us server-side first). Converge
                // locally as a self-removal instead of dead-lettering on an
                // unreconcilable fetch.
                return await ConvergeAsSelfRemovalAsync(channelId, localOwnerId, ct).ConfigureAwait(false);
            }

            return Fail("fetch-group-state", fetchResult.Error!);
        }

        var snapshot = fetchResult.Value!;

        using (await _channelLockService.AcquireLockAsync(channelId, ct).ConfigureAwait(false))
        {
            group = await _channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
            if (group is null)
            {
                return Fail("reload-channel", new DomainError(DomainErrorCodes.ChannelNotFound, "Group channel was not found."));
            }

            credentials = await _credentialsRepo.GetAsync(channelId, ct).ConfigureAwait(false);
            if (credentials is null || credentials.LocalBlobKey is null)
            {
                return Fail("reload-credentials", new DomainError(DomainErrorCodes.CredentialsNotFound, "Group credentials or relay endpoint missing."));
            }

            if (snapshot.Revision.Value <= group.CurrentEpoch.Value)
            {
                await TryIngestEndorsementsAsync(
                    channelId,
                    localOwnerId,
                    snapshot.GroupSendEndorsements,
                    cachedCredential.ServerPublicParams,
                    ct).ConfigureAwait(false);
                return DomainResult.Success();
            }

            var preRebaseActiveMemberIds = group.ActiveMembers.Select(member => member.Id).ToHashSet();

            using var lockedMasterKeyCopy = GroupMasterKey.FromSpan(credentials.MasterKey.Span);
            var hydratedResult = HydrateMembersFromSnapshot(
                channelId,
                lockedMasterKeyCopy,
                credentials.LocalBlobKey,
                snapshot,
                _zkGroupCrypto,
                _wireCodec,
                _cryptoEngine);
            if (hydratedResult.IsFailure)
            {
                return Fail("hydrate-snapshot", hydratedResult.Error!);
            }

            var (title, disappearingMessageTimerSeconds, members, avatar, description) = hydratedResult.Value;
            var rebaseResult = group.Rebase(
                snapshot.Revision,
                members,
                _cryptoEngine,
                _timeProvider,
                title,
                updateDisappearingTimer: true,
                disappearingMessageTimerSeconds: disappearingMessageTimerSeconds,
                updateGroupProfile: true,
                avatar: avatar,
                description: description);
            if (rebaseResult.IsFailure)
            {
                return Fail("commit-rebase", rebaseResult.Error!);
            }

            var postRebaseActiveMemberIds = group.ActiveMembers.Select(member => member.Id).ToHashSet();
            var removedMemberIds = preRebaseActiveMemberIds.Where(id => !postRebaseActiveMemberIds.Contains(id)).ToArray();

            foreach (var member in group.ActiveMembers)
            {
                if (member.Id == localOwnerId || member.ProfileCredential is not { } cred)
                {
                    continue;
                }

                if (cred.VerifySignature(channelId, member.Id, _cryptoEngine))
                {
                    var pinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(
                        localOwnerId,
                        member.Id,
                        cred.IdentityPublicKey,
                        _timeProvider.UtcNow,
                        IdentityTrustDirection.Receiving,
                        ct).ConfigureAwait(false);
                    if (pinOutcome == IdentityPinOutcome.KeyRotatedNeedsApproval)
                    {
                        await _eventPublisher.PublishAsync(new PeerIdentityKeyChangedEvent(
                            localOwnerId, member.Id, _timeProvider.UtcNow), ct).ConfigureAwait(false);
                    }
                }
            }

            credentials.UpdateEpoch(snapshot.Revision);
            await _persistenceUnit.SaveGroupAndCredentialsAsync(group, credentials, ct).ConfigureAwait(false);
            await TryIngestEndorsementsAsync(
                channelId,
                localOwnerId,
                snapshot.GroupSendEndorsements,
                cachedCredential.ServerPublicParams,
                ct).ConfigureAwait(false);

            foreach (var removedMemberId in removedMemberIds)
            {
                await _eventPublisher.PublishAsync(new GroupMemberRemovedApplicationEvent(
                    channelId,
                    removedMemberId,
                    snapshot.Revision,
                    _timeProvider.UtcNow), ct).ConfigureAwait(false);
            }

            await _eventPublisher.PublishAsync(new GroupRosterSynchronizedApplicationEvent(
                channelId,
                localOwnerId,
                snapshot.Revision,
                _timeProvider.UtcNow), ct).ConfigureAwait(false);

            return DomainResult.Success();
        }
    }

    public static DomainResult<(
        string Title,
        uint? TimerSeconds,
        IReadOnlyList<ChannelMember> Members,
        GroupAvatarState Avatar,
        GroupDescription? Description)> HydrateMembersFromSnapshot(
        ChannelId channelId,
        GroupMasterKey masterKey,
        BlobKey blobKey,
        GroupStateRelaySnapshot snapshot,
        IZkGroupCryptoOperations zkGroupCrypto,
        IGroupWireCodec wireCodec,
        ICryptoEngine cryptoEngine)
    {
        ArgumentNullException.ThrowIfNull(masterKey);
        ArgumentNullException.ThrowIfNull(blobKey);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(zkGroupCrypto);
        ArgumentNullException.ThrowIfNull(wireCodec);
        ArgumentNullException.ThrowIfNull(cryptoEngine);

        var titleResult = wireCodec.DecryptTitle(snapshot.EncryptedTitle, blobKey, channelId);
        if (titleResult.IsFailure)
        {
            return HydrateFailure(titleResult.Error!);
        }

        var timerResult = wireCodec.DecryptDisappearingTimer(snapshot.EncryptedDisappearingTimer, blobKey, channelId);
        if (timerResult.IsFailure)
        {
            return HydrateFailure(timerResult.Error!);
        }

        var avatar = (GroupAvatarState)new GroupAvatarState.None();
        if (snapshot.EncryptedAvatar is not null)
        {
            var avatarResult = wireCodec.DecryptAvatar(snapshot.EncryptedAvatar, blobKey, channelId);
            if (avatarResult.IsFailure)
            {
                return HydrateFailure(avatarResult.Error!);
            }

            avatar = new GroupAvatarState.Custom(avatarResult.Value!);
        }

        GroupDescription? description = null;
        if (snapshot.EncryptedDescription is not null)
        {
            var descriptionResult = wireCodec.DecryptDescription(snapshot.EncryptedDescription, blobKey, channelId);
            if (descriptionResult.IsFailure)
            {
                return HydrateFailure(descriptionResult.Error!);
            }

            var descriptionVoResult = GroupDescription.Create(descriptionResult.Value!);
            if (descriptionVoResult.IsFailure)
            {
                return HydrateFailure(descriptionVoResult.Error!);
            }

            description = descriptionVoResult.Value!;
        }

        var members = new List<ChannelMember>(snapshot.ActiveMembers.Count + snapshot.PendingMembers.Count);

        foreach (var entry in snapshot.ActiveMembers)
        {
            var memberIdResult = zkGroupCrypto.DecryptAci(masterKey, entry.UuidCiphertext);
            if (memberIdResult.IsFailure)
            {
                return HydrateFailure(memberIdResult.Error!);
            }

            var memberId = memberIdResult.Value;
            GroupMemberProfileCredential? cred = null;
            if (entry.EncryptedProfileCredential is not null)
            {
                var credResult = wireCodec.DecryptMemberProfile(
                    entry.EncryptedProfileCredential, blobKey, channelId, entry.UuidCiphertext);
                if (credResult.IsFailure)
                {
                    return HydrateFailure(credResult.Error!);
                }

                cred = credResult.Value!;
                if (!cred.VerifySignature(channelId, memberId, cryptoEngine))
                {
                    cred.Zeroize();
                    return HydrateFailure(new DomainError(
                        "INVALID_MEMBER_CREDENTIAL",
                        $"Member {memberId} profile credential signature verification failed."));
                }
            }

            members.Add(new ChannelMember(
                memberId,
                entry.Role,
                new MembershipState.Active(entry.JoinedAtEpoch, entry.JoinedAtUtc),
                cred));
        }

        foreach (var pending in snapshot.PendingMembers)
        {
            var inviteeResult = zkGroupCrypto.DecryptAci(masterKey, pending.UuidCiphertext);
            if (inviteeResult.IsFailure)
            {
                return HydrateFailure(inviteeResult.Error!);
            }

            var inviterResult = zkGroupCrypto.DecryptAci(masterKey, pending.AddedByCiphertext);
            if (inviterResult.IsFailure || !inviterResult.Value.IsValid)
            {
                return HydrateFailure(new DomainError(
                    "INVALID_INVITER_ID",
                    "Pending member inviter ciphertext could not be decrypted to a valid identity."));
            }

            members.Add(new ChannelMember(
                inviteeResult.Value,
                pending.Role,
                new MembershipState.Invited(inviterResult.Value, pending.InvitedAtUtc)));
        }

        return DomainResult<(string, uint?, IReadOnlyList<ChannelMember>, GroupAvatarState, GroupDescription?)>.Success(
            (titleResult.Value!, timerResult.Value, members, avatar, description));

        static DomainResult<(string, uint?, IReadOnlyList<ChannelMember>, GroupAvatarState, GroupDescription?)> HydrateFailure(DomainError error) =>
            DomainResult<(string, uint?, IReadOnlyList<ChannelMember>, GroupAvatarState, GroupDescription?)>.Failure(error);
    }

    /// <summary>
    /// Converges the local aggregate after the relay rejects a freshly-credentialed
    /// membership presentation — the remote roster is authoritative for membership.
    /// Runs inside the channel lock on freshly-loaded state so a concurrent ingress
    /// apply or reconcile cannot lose the removal.
    /// </summary>
    private async Task<DomainResult> ConvergeAsSelfRemovalAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        CancellationToken ct)
    {
        using (await _channelLockService.AcquireLockAsync(channelId, ct).ConfigureAwait(false))
        {
            var group = await _channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
            if (group is null)
            {
                _logger.LogWarning(
                    "Group self-removal convergence failed for channel {ChannelId} (owner {OwnerId}): channel not found",
                    channelId, localOwnerId);
                return DomainResult.Failure(new DomainError(DomainErrorCodes.ChannelNotFound, "Group channel was not found."));
            }

            var credentials = await _credentialsRepo.GetAsync(channelId, ct).ConfigureAwait(false);
            if (credentials is null)
            {
                _logger.LogWarning(
                    "Group self-removal convergence failed for channel {ChannelId} (owner {OwnerId}): credentials not found",
                    channelId, localOwnerId);
                return DomainResult.Failure(new DomainError(DomainErrorCodes.CredentialsNotFound, "Group credentials were not found."));
            }

            // A concurrent reconcile or ingress apply may already have converged the
            // local roster — removing again would corrupt the member map.
            if (group.Members.All(m => m.Id != localOwnerId))
            {
                return DomainResult.Success();
            }

            var removalResult = group.RemoveMemberByRosterAuthority(localOwnerId, _timeProvider);
            if (removalResult.IsFailure)
            {
                _logger.LogWarning(
                    "Group self-removal convergence failed for channel {ChannelId} (owner {OwnerId}): {ErrorCode} - {ErrorDescription}",
                    channelId, localOwnerId, removalResult.Error!.Code, removalResult.Error!.Description);
                return DomainResult.Failure(removalResult.Error!);
            }

            await _persistenceUnit.SaveGroupAndCredentialsAsync(group, credentials, ct).ConfigureAwait(false);
            group.ClearDomainEvents();
            await _eventPublisher.PublishAsync(new GroupMemberRemovedApplicationEvent(
                channelId, localOwnerId, group.CurrentEpoch, _timeProvider.UtcNow), ct).ConfigureAwait(false);
        }

        return DomainResult.Success();
    }

    private async Task<DomainResult<CachedAuthCredential>> AcquireAuthCredentialAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        CancellationToken ct)
    {
        var resolved = await ResolveRelayIdentityAndRedemptionAsync(endpoint, ownerIdentityId, ct).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return DomainResult<CachedAuthCredential>.Failure(resolved.Error!);
        }

        var (relayIdentityId, redemptionTime) = resolved.Value!;
        var cached = await _authCredentialStore.GetAsync(relayIdentityId, ownerIdentityId, redemptionTime, ct).ConfigureAwait(false);
        if (cached is not null)
        {
            return DomainResult<CachedAuthCredential>.Success(cached);
        }

        return await IssueAndCacheCredentialAsync(endpoint, relayIdentityId, ownerIdentityId, redemptionTime, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Issues a fresh auth credential, bypassing the cache and overwriting any stale
    /// entry. Used to distinguish a genuinely rejected membership presentation
    /// (roster-authoritative eviction) from a stale-credential verification failure.
    /// </summary>
    private async Task<DomainResult<CachedAuthCredential>> IssueFreshAuthCredentialAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        CancellationToken ct)
    {
        var resolved = await ResolveRelayIdentityAndRedemptionAsync(endpoint, ownerIdentityId, ct).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return DomainResult<CachedAuthCredential>.Failure(resolved.Error!);
        }

        var (relayIdentityId, redemptionTime) = resolved.Value!;
        return await IssueAndCacheCredentialAsync(endpoint, relayIdentityId, ownerIdentityId, redemptionTime, ct).ConfigureAwait(false);
    }

    private async Task<DomainResult<(PublicIdentityId RelayIdentityId, ulong RedemptionTimeEpochSeconds)>> ResolveRelayIdentityAndRedemptionAsync(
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
            return DomainResult<(PublicIdentityId, ulong)>.Failure(new DomainError(
                "RELAY_NOT_LINKED",
                $"Identity {ownerIdentityId} is not linked to relay endpoint {endpoint.Value}."));
        }

        var unixSeconds = _timeProvider.UtcNow.ToUnixTimeSeconds();
        var redemptionTime = (ulong)(unixSeconds / 86400) * 86400;

        return DomainResult<(PublicIdentityId, ulong)>.Success((relayEntry.RelayIdentityId, redemptionTime));
    }

    private async Task<DomainResult<CachedAuthCredential>> IssueAndCacheCredentialAsync(
        RelayEndpoint endpoint,
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        ulong redemptionTime,
        CancellationToken ct)
    {
        var issuanceResult = await _authCredentialClient.IssueAuthCredentialAsync(
            endpoint, ownerIdentityId, redemptionTime, ct).ConfigureAwait(false);
        if (issuanceResult.IsFailure)
        {
            return DomainResult<CachedAuthCredential>.Failure(issuanceResult.Error!);
        }

        var issuance = issuanceResult.Value!;
        var receiveResult = _proofEngine.ReceiveAuthCredential(
            issuance.Response,
            ownerIdentityId,
            redemptionTime,
            issuance.ServerPublicParams);
        if (receiveResult.IsFailure)
        {
            return DomainResult<CachedAuthCredential>.Failure(receiveResult.Error!);
        }

        var credential = new CachedAuthCredential(
            issuance.ServerPublicParams,
            receiveResult.Value!,
            redemptionTime);
        await _authCredentialStore.SaveAsync(relayIdentityId, ownerIdentityId, credential, ct).ConfigureAwait(false);
        return DomainResult<CachedAuthCredential>.Success(credential);
    }

    private async Task TryIngestEndorsementsAsync(
        ChannelId groupId,
        PublicIdentityId localOwnerId,
        GroupSendEndorsementsResponseBytes? endorsements,
        ServerPublicParamsBytes? serverPublicParams,
        CancellationToken ct)
    {
        if (endorsements is null || serverPublicParams is null)
        {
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
                    ingestResult.Error.Code,
                    ingestResult.Error.Description);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Group-send endorsement ingestion for group {ChannelId} threw an exception.", groupId);
        }
    }
}
