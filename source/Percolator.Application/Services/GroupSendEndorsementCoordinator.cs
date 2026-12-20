namespace Percolator.Application.Services;

using System.Collections.Concurrent;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Coordinates relay-issued group-send endorsements for one local group membership.
/// Endorsements are cached per group/local owner and converted into full tokens only
/// after recipient ACIs are deduplicated and expiration has been checked.
/// </summary>
public sealed class GroupSendEndorsementCoordinator
{
    private readonly IGroupSendEndorsementStore _store;
    private readonly IZkProofEngine _zkProofEngine;
    private readonly IGroupCredentialsRepository _credentialsRepository;
    private readonly IChannelRepository _channelRepository;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ConcurrentDictionary<(ChannelId, PublicIdentityId), Dictionary<PublicIdentityId, (GroupSendEndorsementBytes Endorsement, ulong ExpirationEpochSeconds)>> _removedMemberEndorsements = new();

    public GroupSendEndorsementCoordinator(
        IGroupSendEndorsementStore store,
        IZkProofEngine zkProofEngine,
        IGroupCredentialsRepository credentialsRepository,
        IChannelRepository channelRepository,
        IDateTimeProvider timeProvider)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _zkProofEngine = zkProofEngine ?? throw new ArgumentNullException(nameof(zkProofEngine));
        _credentialsRepository = credentialsRepository ?? throw new ArgumentNullException(nameof(credentialsRepository));
        _channelRepository = channelRepository ?? throw new ArgumentNullException(nameof(channelRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>
    /// Verifies and atomically replaces the cached endorsement set for the current active
    /// roster. A null response is a no-op because absence means the relay did not issue a
    /// replacement in that response.
    /// </summary>
    public async Task<DomainResult> IngestEndorsementsAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        GroupSendEndorsementsResponseBytes? endorsementsResponse,
        ServerPublicParamsBytes serverPublicParams,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(serverPublicParams);
        if (endorsementsResponse == null)
        {
            return DomainResult.Success();
        }

        var group = await _channelRepository.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
        if (group == null)
        {
            return DomainResult.Failure(new DomainError(
                "GROUP_NOT_FOUND", "Cannot ingest group-send endorsements for an unknown group."));
        }

        var activeMemberIds = group.ActiveMembers.Select(member => member.Id).ToArray();
        if (!activeMemberIds.Contains(localOwnerId))
        {
            return DomainResult.Failure(new DomainError(
                "GROUP_SEND_NOT_ACTIVE_MEMBER", "The local owner is not an active member of the group."));
        }

        var credentials = await _credentialsRepository.GetAsync(channelId, ct).ConfigureAwait(false);
        if (credentials == null)
        {
            return DomainResult.Failure(new DomainError(
                "GROUP_CREDENTIALS_NOT_FOUND", "Group credentials are required to verify group-send endorsements."));
        }

        var received = _zkProofEngine.ReceiveGroupSendEndorsements(
            endorsementsResponse,
            activeMemberIds,
            _timeProvider.UtcNow,
            credentials.MasterKey,
            serverPublicParams);
        if (received.IsFailure)
        {
            return DomainResult.Failure(received.Error!);
        }

        if (received.Value!.Count != activeMemberIds.Length)
        {
            return DomainResult.Failure(new DomainError(
                "GROUP_SEND_ENDORSEMENTS_INVALID",
                "Relay endorsement count does not match the active group roster."));
        }

        var expiration = _zkProofEngine.GetGroupSendEndorsementsExpiration(endorsementsResponse);
        if (expiration.IsFailure)
        {
            return DomainResult.Failure(expiration.Error!);
        }

        var perMember = new Dictionary<PublicIdentityId, GroupSendEndorsementBytes>();
        for (var index = 0; index < activeMemberIds.Length; index++)
        {
            perMember[activeMemberIds[index]] = received.Value[index];
        }

        var nowEpochSeconds = checked((ulong)_timeProvider.UtcNow.ToUnixTimeSeconds());
        var removedMap = _removedMemberEndorsements.GetOrAdd(
            (channelId, localOwnerId),
            static _ => new Dictionary<PublicIdentityId, (GroupSendEndorsementBytes, ulong)>());
        lock (removedMap)
        {
            PruneRemovedEndorsements(removedMap, nowEpochSeconds);
            if (_store.TryGet(channelId, localOwnerId, out var prevEntry) &&
                prevEntry != null &&
                prevEntry.ExpirationEpochSeconds > nowEpochSeconds)
            {
                foreach (var (prevMemberId, prevEndorsement) in prevEntry.PerMember)
                {
                    if (!perMember.ContainsKey(prevMemberId))
                    {
                        removedMap[prevMemberId] = (prevEndorsement, prevEntry.ExpirationEpochSeconds);
                    }
                }
            }

            while (removedMap.Count > GroupChannel.MaxGroupMembers)
            {
                var earliestKey = removedMap
                    .OrderBy(kvp => kvp.Value.ExpirationEpochSeconds)
                    .First().Key;
                removedMap.Remove(earliestKey);
            }
        }

        _store.Set(
            channelId,
            localOwnerId,
            new GroupSendEndorsementCacheEntry(perMember, expiration.Value));
        return DomainResult.Success();
    }

    /// <summary>
    /// Builds one full token covering the unique recipient ACIs represented by potentially
    /// multi-device recipient entries. The local sender is always excluded.
    /// </summary>
    public async Task<DomainResult<GroupSendFullTokenBytes>> BuildCombinedTokenAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        IReadOnlyCollection<RelayDeviceAccountId> recipientDevices,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(recipientDevices);

        var recipientIds = recipientDevices
            .Select(recipient => recipient.OwnerIdentityId)
            .Where(recipientId => recipientId != localOwnerId)
            .Distinct()
            .ToArray();
        if (recipientIds.Length == 0)
        {
            return DomainResult<GroupSendFullTokenBytes>.Failure(new DomainError(
                "GROUP_SEND_NO_RECIPIENTS", "No non-self recipient endorsements were requested."));
        }

        var prepared = await PrepareEndorsementsAsync(channelId, localOwnerId, recipientIds, ct).ConfigureAwait(false);
        if (prepared.IsFailure)
        {
            return DomainResult<GroupSendFullTokenBytes>.Failure(prepared.Error!);
        }

        var (endorsements, masterKey, expirationEpochSeconds) = prepared.Value;
        GroupSendEndorsementBytes endorsement;
        if (endorsements.Count == 1)
        {
            endorsement = endorsements[0];
        }
        else
        {
            var combined = _zkProofEngine.CombineGroupSendEndorsements(endorsements);
            if (combined.IsFailure)
            {
                return DomainResult<GroupSendFullTokenBytes>.Failure(combined.Error!);
            }

            endorsement = combined.Value!;
        }

        return _zkProofEngine.CreateGroupSendFullToken(endorsement, masterKey, expirationEpochSeconds);
    }

    public bool HasValidSingleMemberEndorsement(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        PublicIdentityId memberId)
    {
        var nowEpochSeconds = checked((ulong)_timeProvider.UtcNow.ToUnixTimeSeconds());
        if (_store.TryGet(channelId, localOwnerId, out var entry) &&
            entry != null &&
            entry.ExpirationEpochSeconds > nowEpochSeconds &&
            entry.PerMember.ContainsKey(memberId))
        {
            return true;
        }

        if (_removedMemberEndorsements.TryGetValue((channelId, localOwnerId), out var removedMap))
        {
            lock (removedMap)
            {
                PruneRemovedEndorsements(removedMap, nowEpochSeconds);
                if (removedMap.TryGetValue(memberId, out var retained) &&
                    retained.ExpirationEpochSeconds > nowEpochSeconds)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Builds a single-member full token authorizing an anonymous pre-key fetch for one
    /// active group member (or a recently removed member with a valid retained endorsement).
    /// </summary>
    public async Task<DomainResult<GroupSendFullTokenBytes>> BuildSingleMemberTokenAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        PublicIdentityId memberId,
        CancellationToken ct = default)
    {
        var prepared = await PrepareEndorsementsAsync(channelId, localOwnerId, new[] { memberId }, ct).ConfigureAwait(false);
        if (prepared.IsSuccess)
        {
            var (endorsements, masterKey, expirationEpochSeconds) = prepared.Value;
            return _zkProofEngine.CreateGroupSendFullToken(endorsements[0], masterKey, expirationEpochSeconds);
        }

        if (prepared.Error!.Code == "GROUP_SEND_ENDORSEMENT_MISSING" &&
            _removedMemberEndorsements.TryGetValue((channelId, localOwnerId), out var removedMap))
        {
            var nowEpochSeconds = checked((ulong)_timeProvider.UtcNow.ToUnixTimeSeconds());
            (GroupSendEndorsementBytes Endorsement, ulong ExpirationEpochSeconds) retained = default;
            var found = false;
            lock (removedMap)
            {
                PruneRemovedEndorsements(removedMap, nowEpochSeconds);
                found = removedMap.TryGetValue(memberId, out retained) && retained.ExpirationEpochSeconds > nowEpochSeconds;
            }

            if (found)
            {
                var credentials = await _credentialsRepository.GetAsync(channelId, ct).ConfigureAwait(false);
                if (credentials == null)
                {
                    return DomainResult<GroupSendFullTokenBytes>.Failure(
                        new DomainError("GROUP_CREDENTIALS_NOT_FOUND", "Group credentials are required to create a group-send token."));
                }

                return _zkProofEngine.CreateGroupSendFullToken(
                    retained.Endorsement, credentials.MasterKey, retained.ExpirationEpochSeconds);
            }
        }

        return DomainResult<GroupSendFullTokenBytes>.Failure(prepared.Error!);
    }

    private async Task<DomainResult<(IReadOnlyList<GroupSendEndorsementBytes> Endorsements, GroupMasterKey MasterKey, ulong ExpirationEpochSeconds)>> PrepareEndorsementsAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        IReadOnlyCollection<PublicIdentityId> memberIds,
        CancellationToken ct)
    {
        if (!_store.TryGet(channelId, localOwnerId, out var entry) || entry == null)
        {
            return DomainResult<(IReadOnlyList<GroupSendEndorsementBytes>, GroupMasterKey, ulong)>.Failure(
                new DomainError("GROUP_SEND_ENDORSEMENTS_MISSING", "No group-send endorsements are cached for this group."));
        }

        var nowEpochSeconds = checked((ulong)_timeProvider.UtcNow.ToUnixTimeSeconds());
        if (_removedMemberEndorsements.TryGetValue((channelId, localOwnerId), out var removedMap))
        {
            lock (removedMap)
            {
                PruneRemovedEndorsements(removedMap, nowEpochSeconds);
            }
        }

        if (entry.ExpirationEpochSeconds <= nowEpochSeconds)
        {
            _store.Remove(channelId, localOwnerId);
            return DomainResult<(IReadOnlyList<GroupSendEndorsementBytes>, GroupMasterKey, ulong)>.Failure(
                new DomainError("GROUP_SEND_ENDORSEMENTS_EXPIRED", "Cached group-send endorsements have expired."));
        }

        var credentials = await _credentialsRepository.GetAsync(channelId, ct).ConfigureAwait(false);
        if (credentials == null)
        {
            return DomainResult<(IReadOnlyList<GroupSendEndorsementBytes>, GroupMasterKey, ulong)>.Failure(
                new DomainError("GROUP_CREDENTIALS_NOT_FOUND", "Group credentials are required to create a group-send token."));
        }

        var endorsements = new List<GroupSendEndorsementBytes>(memberIds.Count);
        foreach (var memberId in memberIds)
        {
            if (!entry.PerMember.TryGetValue(memberId, out var endorsement))
            {
                return DomainResult<(IReadOnlyList<GroupSendEndorsementBytes>, GroupMasterKey, ulong)>.Failure(
                    new DomainError("GROUP_SEND_ENDORSEMENT_MISSING", $"No endorsement is cached for group member {memberId.Value}."));
            }

            endorsements.Add(endorsement);
        }

        return DomainResult<(IReadOnlyList<GroupSendEndorsementBytes>, GroupMasterKey, ulong)>.Success(
            (endorsements, credentials.MasterKey, entry.ExpirationEpochSeconds));
    }

    private static void PruneRemovedEndorsements(
        Dictionary<PublicIdentityId, (GroupSendEndorsementBytes Endorsement, ulong ExpirationEpochSeconds)> map,
        ulong nowEpochSeconds)
    {
        if (map.Count == 0)
        {
            return;
        }

        var expired = map
            .Where(kvp => kvp.Value.ExpirationEpochSeconds <= nowEpochSeconds)
            .Select(kvp => kvp.Key)
            .ToArray();
        foreach (var key in expired)
        {
            map.Remove(key);
        }
    }
}
