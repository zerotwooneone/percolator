using Percolator.Apps.Chat.Features.Groups;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

public sealed class FakeGroupLifecycleService : IGroupLifecycleService
{
    public int ApplyInboundGroupChangeCallCount { get; private set; }
    public ApplyInboundGroupChangeCommand? LastInboundChangeCommand { get; private set; }
    public DomainResult ResultToReturn { get; set; } = DomainResult.Success();

    public ValueTask<DomainResult<ChannelId>> CreateGroupAsync(CreateGroupCommand command, CancellationToken ct = default)
        => ValueTask.FromResult(DomainResult<ChannelId>.Success(ChannelId.New()));

    public ValueTask<DomainResult> AcceptGroupInvitationAsync(AcceptGroupInvitationCommand command, CancellationToken ct = default)
        => ValueTask.FromResult(DomainResult.Success());

    public ValueTask<DomainResult> DeclineGroupInvitationAsync(DeclineGroupInvitationCommand command, CancellationToken ct = default)
        => ValueTask.FromResult(DomainResult.Success());

    public ValueTask<DomainResult> EvictGroupMemberAsync(EvictGroupMemberCommand command, CancellationToken ct = default)
        => ValueTask.FromResult(DomainResult.Success());

    public ValueTask<DomainResult> RenameGroupAsync(RenameGroupCommand command, CancellationToken ct = default)
        => ValueTask.FromResult(DomainResult.Success());

    public ValueTask<DomainResult> SetGroupDisappearingTimerAsync(
        ChannelId channelId,
        PublicIdentityId actorId,
        uint? timerSeconds,
        CancellationToken ct = default)
        => ValueTask.FromResult(DomainResult.Success());

    public ValueTask<DomainResult> ApplyInboundGroupChangeAsync(ApplyInboundGroupChangeCommand command, CancellationToken ct = default)
    {
        ApplyInboundGroupChangeCallCount++;
        LastInboundChangeCommand = command;
        return ValueTask.FromResult(ResultToReturn);
    }

    public ValueTask<DomainResult> ExpireStaleInvitationsAsync(CancellationToken ct = default)
        => ValueTask.FromResult(DomainResult.Success());
}
