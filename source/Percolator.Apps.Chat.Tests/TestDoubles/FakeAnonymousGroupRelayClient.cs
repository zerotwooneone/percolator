using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

/// <summary>
/// In-memory anonymous group relay fake with controllable epoch-conflict behavior.
/// Tracks committed blobs per group so lifecycle tests can assert relay-first sequencing.
/// </summary>
public sealed class FakeAnonymousGroupRelayClient : IAnonymousGroupRelayClient
{
    public sealed record CommittedChange(
        EpochNumber BaseRevision,
        EncryptedEntriesBlob NewBlob,
        GroupChangeActionsBytes Actions,
        EpochNumber ResultingRevision,
        IReadOnlyList<UuidCiphertextBytes> AdminUuidCiphertexts,
        IReadOnlyList<UuidCiphertextBytes> ActiveUuidCiphertexts,
        IReadOnlyList<UuidCiphertextBytes> PendingUuidCiphertexts);

    private readonly Dictionary<ChannelId, (EpochNumber Revision, EncryptedEntriesBlob Blob)> _groups = [];

    public List<CreateGroupRelayRequest> CreateRequests { get; } = [];
    public List<CommittedChange> CommittedChanges { get; } = [];
    public int ApplyCallCount { get; private set; }
    public int FetchCallCount { get; private set; }

    /// <summary>While positive, ApplyGroupChange calls fail with EPOCH_CONFLICT and the relay revision is externally bumped.</summary>
    public int EpochConflictsToInject { get; set; }
    public DomainError? ApplyErrorToReturn { get; set; }
    public DomainError? CreateErrorToReturn { get; set; }
    public DomainError? FetchErrorToReturn { get; set; }

    public Task<DomainResult<CreateGroupRelayResult>> CreateGroupAsync(CreateGroupRelayRequest request, CancellationToken ct)
    {
        CreateRequests.Add(request);
        if (CreateErrorToReturn.HasValue)
        {
            return Task.FromResult(DomainResult<CreateGroupRelayResult>.Failure(CreateErrorToReturn.Value));
        }

        _groups[request.ChannelId] = (EpochNumber.Genesis, request.InitialStateBlob);
        return Task.FromResult(DomainResult<CreateGroupRelayResult>.Success(
            new CreateGroupRelayResult(EpochNumber.Genesis, null)));
    }

    public Task<DomainResult<GroupChangeRelayResult>> ApplyGroupChangeAsync(ApplyGroupChangeRelayRequest request, CancellationToken ct)
    {
        ApplyCallCount++;
        if (ApplyErrorToReturn.HasValue)
        {
            return Task.FromResult(DomainResult<GroupChangeRelayResult>.Failure(ApplyErrorToReturn.Value));
        }

        if (EpochConflictsToInject > 0)
        {
            EpochConflictsToInject--;
            // Simulate a competing commit that bumped the relay revision.
            if (_groups.TryGetValue(request.ChannelId, out var conflicted))
            {
                _groups[request.ChannelId] = (new EpochNumber(conflicted.Revision.Value + 1), conflicted.Blob);
            }

            return Task.FromResult(DomainResult<GroupChangeRelayResult>.Failure(
                new DomainError("EPOCH_CONFLICT", "Base revision does not match the current relay revision.")));
        }

        if (!_groups.TryGetValue(request.ChannelId, out var state))
        {
            return Task.FromResult(DomainResult<GroupChangeRelayResult>.Failure(
                new DomainError("GROUP_NOT_FOUND", "Group not found on relay.")));
        }

        if (request.ExpectedRevision != state.Revision)
        {
            return Task.FromResult(DomainResult<GroupChangeRelayResult>.Failure(
                new DomainError("EPOCH_CONFLICT", "Base revision does not match the current relay revision.")));
        }

        var newRevision = new EpochNumber(state.Revision.Value + 1);
        _groups[request.ChannelId] = (newRevision, request.NewStateBlob);
        CommittedChanges.Add(new CommittedChange(
            request.ExpectedRevision,
            request.NewStateBlob,
            request.ChangeActions,
            newRevision,
            request.AdminUuidCiphertexts,
            request.ActiveUuidCiphertexts,
            request.PendingUuidCiphertexts));

        var signedChange = SignedGroupChangeBytes.FromSpan(request.ChangeActions.Span.ToArray());
        return Task.FromResult(DomainResult<GroupChangeRelayResult>.Success(
            new GroupChangeRelayResult(newRevision, signedChange, null)));
    }

    public Task<DomainResult<GroupStateRelaySnapshot>> FetchGroupStateAsync(
        ChannelId channelId,
        RelayEndpoint relayEndpoint,
        ZkPresentationBytes authPresentation,
        CancellationToken ct)
    {
        FetchCallCount++;
        if (FetchErrorToReturn.HasValue)
        {
            return Task.FromResult(DomainResult<GroupStateRelaySnapshot>.Failure(FetchErrorToReturn.Value));
        }

        if (!_groups.TryGetValue(channelId, out var state))
        {
            return Task.FromResult(DomainResult<GroupStateRelaySnapshot>.Failure(
                new DomainError("GROUP_NOT_FOUND", "Group not found on relay.")));
        }

        return Task.FromResult(DomainResult<GroupStateRelaySnapshot>.Success(
            new GroupStateRelaySnapshot(state.Revision, ZkGroupPublicParams.FromSpan(new byte[64]), state.Blob, null)));
    }

    /// <summary>Seeds a group at a specific revision/blob directly (for invitee-side tests).</summary>
    public void SeedGroup(ChannelId channelId, EpochNumber revision, EncryptedEntriesBlob blob)
    {
        _groups[channelId] = (revision, blob);
    }
}
