namespace Percolator.Apps.Chat.Tests.TestDoubles;

using Percolator.Application.Groups;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>Gate that simply runs the reconcile action — no coalescing or cooldown.</summary>
internal sealed class FakeGroupReconcileGate : IGroupReconcileGate
{
    public int CallCount { get; private set; }

    public async ValueTask<DomainResult> ExecuteCoalescedAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        Func<CancellationToken, ValueTask<DomainResult>> reconcileAction,
        CancellationToken ct = default)
    {
        CallCount++;
        return await reconcileAction(ct).ConfigureAwait(false);
    }
}

/// <summary>Synchronizer stub — records calls, runs an optional reconcile hook, returns a scripted result.</summary>
internal sealed class FakeGroupStateSynchronizer : IGroupStateSynchronizer
{
    public DomainResult Result { get; set; } = DomainResult.Success();
    public Func<ChannelId, PublicIdentityId, CancellationToken, ValueTask>? OnReconcile { get; set; }
    public int CallCount { get; private set; }

    public async ValueTask<DomainResult> ReconcileFromRelayAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        CancellationToken ct = default)
    {
        CallCount++;
        if (OnReconcile is not null)
        {
            await OnReconcile(channelId, localOwnerId, ct).ConfigureAwait(false);
        }
        return Result;
    }
}

internal static class ConfirmerFactory
{
    public static PendingGroupMembershipConfirmer Create(
        IChannelRepository channelRepo,
        IGroupReconcileGate? gate = null,
        IGroupStateSynchronizer? synchronizer = null,
        int maxAttempts = 1) =>
        new(
            gate ?? new FakeGroupReconcileGate(),
            synchronizer ?? new FakeGroupStateSynchronizer(),
            channelRepo,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PendingGroupMembershipConfirmer>.Instance,
            maxAttempts: maxAttempts,
            retryDelay: TimeSpan.FromMilliseconds(1));
}
