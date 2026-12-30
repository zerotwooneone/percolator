using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

/// <summary>
/// In-memory anonymous group relay fake backed by <see cref="RelayGroupLedger"/>
/// with controllable epoch-conflict behavior.
/// </summary>
public sealed class FakeAnonymousGroupRelayClient : IAnonymousGroupRelayClient
{
    public sealed record CommittedChange(
        EpochNumber BaseRevision,
        RelayMutationDelta Delta,
        EpochNumber ResultingRevision,
        GroupChangeActionsBytes Actions);

    private readonly Dictionary<ChannelId, RelayGroupLedger> _ledgers = [];
    private readonly FakeZkGroupVerifier _verifier = new();
    private readonly FakeGroupWireCodec _wireCodec = new();
    private readonly ServerSecretParamsBytes _serverSecretParams = ServerSecretParamsBytes.FromSpan(new byte[64]);
    private readonly FakeDateTimeProvider _timeProvider = new(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));
    private readonly PublicIdentityId _relayId = PublicIdentityId.New();

    public List<CreateGroupRelayRequest> CreateRequests { get; } = [];
    public List<CommittedChange> CommittedChanges { get; } = [];
    public int ApplyCallCount { get; private set; }
    public int FetchCallCount { get; private set; }

    public int EpochConflictsToInject { get; set; }
    public DomainError? ApplyErrorToReturn { get; set; }
    public DomainError? CreateErrorToReturn { get; set; }
    public DomainError? FetchErrorToReturn { get; set; }

    public void SeedGroup(
        Percolator.Domain.Channels.Model.GroupChannel group,
        GroupMasterKey masterKey,
        BlobKey blobKey,
        Percolator.Domain.Security.Ports.IZkGroupCryptoOperations zkGroupCrypto,
        IGroupWireCodec wireCodec,
        EpochNumber? epochOverride = null)
    {
        var active = group.Members
            .Where(m => m.IsActive)
            .Select(m =>
            {
                var ct = zkGroupCrypto.EncryptAci(masterKey, m.Id);
                var encCred = m.ProfileCredential is not null
                    ? wireCodec.EncryptMemberProfile(m.ProfileCredential, blobKey, group.Id, ct)
                    : null;
                var joined = (Percolator.Domain.Channels.ValueObjects.MembershipState.Active)m.State;
                return new RelayMemberEntry(ct, m.Role, joined.JoinedAtEpoch, joined.JoinedAtUtc, encCred);
            });
        var pending = group.Members
            .Where(m => m.IsInvited)
            .Select(m =>
            {
                var ct = zkGroupCrypto.EncryptAci(masterKey, m.Id);
                var inv = (Percolator.Domain.Channels.ValueObjects.MembershipState.Invited)m.State;
                var addedBy = zkGroupCrypto.EncryptAci(masterKey, inv.InvitedBy);
                return new RelayPendingMemberEntry(ct, m.Role, addedBy, inv.InvitedAtUtc);
            });

        _ledgers[group.Id] = RelayGroupLedger.Rehydrate(
            group.Id,
            _relayId,
            epochOverride ?? group.CurrentEpoch,
            wireCodec.EncryptTitle(group.Name, blobKey, group.Id),
            wireCodec.EncryptDisappearingTimer(group.DisappearingMessageTimerSeconds, blobKey, group.Id),
            zkGroupCrypto.DerivePublicParams(masterKey),
            active,
            pending,
            _timeProvider.UtcNow,
            group.Avatar is Percolator.Domain.Channels.ValueObjects.GroupAvatarState.Custom seededAvatar
                ? wireCodec.EncryptAvatar(seededAvatar.Avatar, blobKey, group.Id)
                : null,
            group.Description is not null
                ? wireCodec.EncryptDescription(group.Description.Value, blobKey, group.Id)
                : null);
    }

    public Task<DomainResult<CreateGroupRelayResult>> CreateGroupAsync(CreateGroupRelayRequest request, CancellationToken ct)
    {
        CreateRequests.Add(request);
        if (CreateErrorToReturn.HasValue)
        {
            return Task.FromResult(DomainResult<CreateGroupRelayResult>.Failure(CreateErrorToReturn.Value));
        }

        var createResult = RelayGroupLedger.CreateGenesis(
            request.ChannelId,
            _relayId,
            request.EncryptedTitle,
            request.EncryptedDisappearingTimer,
            request.CreatorEncryptedProfile,
            request.InitialPendingMembers,
            request.PublicParams,
            request.AuthPresentation,
            _serverSecretParams,
            _verifier,
            _timeProvider,
            request.EncryptedAvatar,
            request.EncryptedDescription);
        if (createResult.IsFailure)
        {
            return Task.FromResult(DomainResult<CreateGroupRelayResult>.Failure(createResult.Error!));
        }

        _ledgers[request.ChannelId] = createResult.Value!;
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

        if (!_ledgers.TryGetValue(request.ChannelId, out var ledger))
        {
            return Task.FromResult(DomainResult<GroupChangeRelayResult>.Failure(
                new DomainError("GROUP_NOT_FOUND", "Group not found on relay.")));
        }

        if (EpochConflictsToInject > 0)
        {
            EpochConflictsToInject--;
            return Task.FromResult(DomainResult<GroupChangeRelayResult>.Failure(
                new DomainError("EPOCH_CONFLICT", "Base revision does not match the current relay revision.")));
        }

        var commitResult = ledger.CommitMutation(
            request.ExpectedRevision,
            request.Delta,
            request.AuthPresentation,
            _serverSecretParams,
            _verifier,
            _timeProvider);
        if (commitResult.IsFailure)
        {
            return Task.FromResult(DomainResult<GroupChangeRelayResult>.Failure(commitResult.Error!));
        }

        var applied = commitResult.Value!;
        var actions = _wireCodec.SerializeChangeActions(applied);
        CommittedChanges.Add(new CommittedChange(
            request.ExpectedRevision,
            request.Delta,
            applied.NewEpoch,
            actions));

        var signedChange = SignedGroupChangeBytes.FromSpan(actions.Span.ToArray());
        return Task.FromResult(DomainResult<GroupChangeRelayResult>.Success(
            new GroupChangeRelayResult(applied.NewEpoch, signedChange, null)));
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

        if (!_ledgers.TryGetValue(channelId, out var ledger))
        {
            return Task.FromResult(DomainResult<GroupStateRelaySnapshot>.Failure(
                new DomainError("GROUP_NOT_FOUND", "Group not found on relay.")));
        }

        return Task.FromResult(DomainResult<GroupStateRelaySnapshot>.Success(
            new GroupStateRelaySnapshot(
                ledger.CurrentEpoch,
                ledger.PublicParams,
                ledger.EncryptedTitle,
                ledger.EncryptedDisappearingTimer,
                ledger.ActiveMembers.Values.ToArray(),
                ledger.PendingMembers.Values.ToArray(),
                null,
                ledger.EncryptedAvatar,
                ledger.EncryptedDescription)));
    }
}
