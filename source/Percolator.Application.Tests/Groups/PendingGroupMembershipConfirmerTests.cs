using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Application.Groups;
using Percolator.Application.Ports;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;

namespace Percolator.Application.Tests.Groups;

[TestFixture]
public sealed class PendingGroupMembershipConfirmerTests
{
    private InMemoryChannelRepository _channelRepo = null!;
    private TestDateTimeProvider _timeProvider = null!;
    private FakeGroupStateSynchronizer _synchronizer = null!;
    private ScriptedReconcileGate _gate = null!;

    private ChannelId _channelId;
    private PublicIdentityId _ownerId;
    private PublicIdentityId _memberId;

    [SetUp]
    public void SetUp()
    {
        _channelRepo = new InMemoryChannelRepository();
        _timeProvider = new TestDateTimeProvider();
        _synchronizer = new FakeGroupStateSynchronizer();
        _gate = new ScriptedReconcileGate();
        _channelId = ChannelId.New();
        _ownerId = PublicIdentityId.New();
        _memberId = PublicIdentityId.New();
    }

    private PendingGroupMembershipConfirmer CreateConfirmer(int maxAttempts = 5) =>
        new(_gate, _synchronizer, _channelRepo,
            NullLogger<PendingGroupMembershipConfirmer>.Instance,
            maxAttempts: maxAttempts,
            retryDelay: TimeSpan.FromMilliseconds(1));

    private GroupChannel SaveGroupWithPendingMember()
    {
        var group = GroupChannel.CreateGenesis(
            _channelId, _ownerId, "Test Group", _timeProvider,
            initialInvitees: new[] { _memberId }).Value!;
        _channelRepo.SaveGroupAsync(group).GetAwaiter().GetResult();
        return group;
    }

    private void PromoteMemberDuringReconcile()
    {
        _synchronizer.OnReconcile = async (channelId, _) =>
        {
            var group = await _channelRepo.GetGroupByIdAsync(channelId);
            group!.PromotePendingMember(_memberId, _timeProvider).IsSuccess.Should().BeTrue();
            await _channelRepo.SaveGroupAsync(group);
            return DomainResult.Success();
        };
    }

    [Test]
    public async Task TryConfirm_MemberPromotedDuringReconcile_ReturnsTrue()
    {
        SaveGroupWithPendingMember();
        PromoteMemberDuringReconcile();

        var result = await CreateConfirmer().TryConfirmActiveMembershipAsync(_channelId, _ownerId, _memberId, CancellationToken.None);

        result.Should().BeTrue();
        _gate.CallCount.Should().Be(1);
        _synchronizer.CallCount.Should().Be(1);
    }

    [Test]
    public async Task TryConfirm_MemberStillPending_ExhaustsAttemptsAndReturnsFalse()
    {
        SaveGroupWithPendingMember();

        var result = await CreateConfirmer(maxAttempts: 4)
            .TryConfirmActiveMembershipAsync(_channelId, _ownerId, _memberId, CancellationToken.None);

        result.Should().BeFalse();
        _gate.CallCount.Should().Be(4, "a pending member that never promotes must be retried within the bound");
    }

    [Test]
    public async Task TryConfirm_CooldownThenPromoted_RetriesThroughCooldownAndReturnsTrue()
    {
        SaveGroupWithPendingMember();
        PromoteMemberDuringReconcile();
        _gate.ScriptedResults.Enqueue(DomainResult.Failure(new DomainError("RECONCILE_COOLDOWN_ACTIVE", "cooldown")));

        var result = await CreateConfirmer().TryConfirmActiveMembershipAsync(_channelId, _ownerId, _memberId, CancellationToken.None);

        result.Should().BeTrue();
        _gate.CallCount.Should().Be(2, "the cooldown attempt short-circuits before the synchronizer runs");
        _synchronizer.CallCount.Should().Be(1);
    }

    [Test]
    public async Task TryConfirm_TransientFailureThenPromoted_RetriesAndReturnsTrue()
    {
        SaveGroupWithPendingMember();
        PromoteMemberDuringReconcile();
        _gate.ScriptedResults.Enqueue(DomainResult.Failure(new DomainError("RELAY_UNREACHABLE", "relay down")));
        _gate.ScriptedResults.Enqueue(DomainResult.Failure(new DomainError("RECONCILE_COOLDOWN_ACTIVE", "cooldown")));

        var result = await CreateConfirmer().TryConfirmActiveMembershipAsync(_channelId, _ownerId, _memberId, CancellationToken.None);

        result.Should().BeTrue();
        _gate.CallCount.Should().Be(3);
    }

    [Test]
    public async Task TryConfirm_TerminalReconcileFailure_ReturnsFalseWithoutRetrying()
    {
        SaveGroupWithPendingMember();
        _gate.ScriptedResults.Enqueue(DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "owner evicted")));

        var result = await CreateConfirmer().TryConfirmActiveMembershipAsync(_channelId, _ownerId, _memberId, CancellationToken.None);

        result.Should().BeFalse();
        _gate.CallCount.Should().Be(1, "terminal failures cannot self-heal and must not burn the attempt budget");
    }

    [Test]
    public async Task TryConfirm_OwnerNoLongerActive_ReturnsFalse()
    {
        SaveGroupWithPendingMember();
        _synchronizer.OnReconcile = async (channelId, _) =>
        {
            var newOwner = PublicIdentityId.New();
            var replacement = GroupChannel.CreateGenesis(
                channelId, newOwner, "Replaced", _timeProvider,
                initialInvitees: new[] { _ownerId, _memberId }).Value!;
            await _channelRepo.SaveGroupAsync(replacement);
            return DomainResult.Success();
        };

        var result = await CreateConfirmer().TryConfirmActiveMembershipAsync(_channelId, _ownerId, _memberId, CancellationToken.None);

        result.Should().BeFalse();
    }

    [Test]
    public async Task TryConfirm_MemberAbsentFromGroup_ReturnsFalse()
    {
        var stranger = PublicIdentityId.New();
        var group = GroupChannel.CreateGenesis(
            _channelId, _ownerId, "Test Group", _timeProvider,
            initialInvitees: new[] { _memberId }).Value!;
        await _channelRepo.SaveGroupAsync(group);

        var result = await CreateConfirmer().TryConfirmActiveMembershipAsync(_channelId, _ownerId, stranger, CancellationToken.None);

        result.Should().BeFalse();
        _gate.CallCount.Should().Be(1, "a member absent from every roster is not retried");
    }

    private sealed class ScriptedReconcileGate : IGroupReconcileGate
    {
        public Queue<DomainResult> ScriptedResults { get; } = new();
        public int CallCount { get; private set; }

        public async ValueTask<DomainResult> ExecuteCoalescedAsync(
            ChannelId channelId,
            PublicIdentityId localOwnerId,
            Func<CancellationToken, ValueTask<DomainResult>> reconcileAction,
            CancellationToken ct = default)
        {
            CallCount++;
            var scripted = ScriptedResults.Count > 0 ? ScriptedResults.Dequeue() : DomainResult.Success();
            // Mirrors the real gate: non-success results short-circuit without running the action.
            return scripted.IsSuccess
                ? await reconcileAction(ct).ConfigureAwait(false)
                : scripted;
        }
    }

    private sealed class FakeGroupStateSynchronizer : IGroupStateSynchronizer
    {
        public Func<ChannelId, PublicIdentityId, ValueTask<DomainResult>>? OnReconcile { get; set; }
        public int CallCount { get; private set; }

        public ValueTask<DomainResult> ReconcileFromRelayAsync(
            ChannelId channelId,
            PublicIdentityId localOwnerId,
            CancellationToken ct = default)
        {
            CallCount++;
            return OnReconcile?.Invoke(channelId, localOwnerId)
                ?? ValueTask.FromResult(DomainResult.Success());
        }
    }
}
