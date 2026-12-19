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
    private readonly GroupSendEndorsementCoordinator _endorsementCoordinator;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IEventPublisher _eventPublisher;

    public GroupStateSynchronizer(
        IChannelRepository channelRepo,
        IGroupCredentialsRepository credentialsRepo,
        IAnonymousGroupRelayClient relayClient,
        IGroupWireCodec wireCodec,
        IRelayDirectory relayDirectory,
        IAuthCredentialStore authCredentialStore,
        IRelayAuthCredentialClient authCredentialClient,
        IZkProofEngine proofEngine,
        GroupSendEndorsementCoordinator endorsementCoordinator,
        IDateTimeProvider timeProvider,
        IEventPublisher eventPublisher)
    {
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _credentialsRepo = credentialsRepo ?? throw new ArgumentNullException(nameof(credentialsRepo));
        _relayClient = relayClient ?? throw new ArgumentNullException(nameof(relayClient));
        _wireCodec = wireCodec ?? throw new ArgumentNullException(nameof(wireCodec));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _authCredentialStore = authCredentialStore ?? throw new ArgumentNullException(nameof(authCredentialStore));
        _authCredentialClient = authCredentialClient ?? throw new ArgumentNullException(nameof(authCredentialClient));
        _proofEngine = proofEngine ?? throw new ArgumentNullException(nameof(proofEngine));
        _endorsementCoordinator = endorsementCoordinator ?? throw new ArgumentNullException(nameof(endorsementCoordinator));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
    }

    public async ValueTask<DomainResult> ReconcileFromRelayAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        CancellationToken ct = default)
    {
        var group = await _channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
        if (group is null)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_NOT_FOUND", "Group channel was not found."));
        }

        var credentials = await _credentialsRepo.GetAsync(channelId, ct).ConfigureAwait(false);
        if (credentials is null || credentials.LocalBlobKey is null || group.RelayEndpoint is null)
        {
            return DomainResult.Failure(new DomainError("CREDENTIALS_NOT_FOUND", "Group credentials or relay endpoint missing."));
        }

        var credentialResult = await AcquireAuthCredentialAsync(group.RelayEndpoint, localOwnerId, ct).ConfigureAwait(false);
        if (credentialResult.IsFailure)
        {
            return DomainResult.Failure(credentialResult.Error!);
        }

        var cachedCredential = credentialResult.Value!;
        using var masterKeyCopy = GroupMasterKey.FromSpan(credentials.MasterKey.Span);
        var presentation = _proofEngine.PresentAuthCredential(
            cachedCredential.Credential,
            cachedCredential.ServerPublicParams,
            masterKeyCopy);

        var fetchResult = await _relayClient.FetchGroupStateAsync(
            channelId, group.RelayEndpoint, presentation, ct).ConfigureAwait(false);
        if (fetchResult.IsFailure)
        {
            return DomainResult.Failure(fetchResult.Error!);
        }

        var snapshot = fetchResult.Value!;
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

        var rosterResult = _wireCodec.DecryptRoster(
            snapshot.EncryptedStateBlob, credentials.LocalBlobKey, channelId, snapshot.Revision);
        if (rosterResult.IsFailure)
        {
            return DomainResult.Failure(rosterResult.Error!);
        }

        var (title, entries, disappearingMessageTimerSeconds) = rosterResult.Value;
        var members = BuildMembersFromRoster(entries, group.Members.FirstOrDefault()?.Id ?? default, _timeProvider);
        var rebaseResult = group.Rebase(
            snapshot.Revision,
            members,
            _timeProvider,
            title,
            updateDisappearingTimer: true,
            disappearingMessageTimerSeconds: disappearingMessageTimerSeconds);
        if (rebaseResult.IsFailure)
        {
            return rebaseResult;
        }

        var postRebaseActiveMemberIds = group.ActiveMembers.Select(member => member.Id).ToHashSet();
        foreach (var removedMemberId in preRebaseActiveMemberIds.Where(id => !postRebaseActiveMemberIds.Contains(id)))
        {
            await _eventPublisher.PublishAsync(new GroupMemberRemovedApplicationEvent(
                channelId,
                removedMemberId,
                snapshot.Revision,
                _timeProvider.UtcNow), ct).ConfigureAwait(false);
        }

        credentials.UpdateEpoch(snapshot.Revision);
        await _credentialsRepo.SaveAsync(credentials, ct).ConfigureAwait(false);
        await _channelRepo.SaveGroupAsync(group, ct).ConfigureAwait(false);
        await TryIngestEndorsementsAsync(
            channelId,
            localOwnerId,
            snapshot.GroupSendEndorsements,
            cachedCredential.ServerPublicParams,
            ct).ConfigureAwait(false);

        await _eventPublisher.PublishAsync(new GroupRosterSynchronizedApplicationEvent(
            channelId,
            localOwnerId,
            snapshot.Revision,
            _timeProvider.UtcNow), ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    public static IReadOnlyList<ChannelMember> BuildMembersFromRoster(
        IReadOnlyList<RosterEntry> entries,
        PublicIdentityId fallbackInviterId,
        IDateTimeProvider timeProvider)
    {
        var members = new List<ChannelMember>();
        foreach (var entry in entries)
        {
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
                members.Add(new ChannelMember(
                    entry.MemberId,
                    entry.Role,
                    state,
                    entry.MembershipStatus == RosterMembershipStatus.Active ? entry.ProfileCredential : null));
            }
        }

        return members;
    }

    private async Task<DomainResult<CachedAuthCredential>> AcquireAuthCredentialAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        CancellationToken ct)
    {
        var relayEntries = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var isLinked = relayEntries.Any(entry =>
            entry.Endpoint == endpoint &&
            entry.EnabledOwnerIdentityIds.Contains(ownerIdentityId));
        if (!isLinked)
        {
            return DomainResult<CachedAuthCredential>.Failure(new DomainError(
                "RELAY_NOT_LINKED",
                $"Identity {ownerIdentityId} is not linked to relay endpoint {endpoint.Value}."));
        }

        var unixSeconds = _timeProvider.UtcNow.ToUnixTimeSeconds();
        var redemptionTime = (ulong)(unixSeconds / 86400) * 86400;

        var cached = await _authCredentialStore.GetAsync(endpoint, ownerIdentityId, redemptionTime, ct).ConfigureAwait(false);
        if (cached is not null)
        {
            return DomainResult<CachedAuthCredential>.Success(cached);
        }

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
        await _authCredentialStore.SaveAsync(endpoint, ownerIdentityId, credential, ct).ConfigureAwait(false);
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
            await _endorsementCoordinator.IngestEndorsementsAsync(
                groupId,
                localOwnerId,
                endorsements,
                serverPublicParams,
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
        }
    }
}
