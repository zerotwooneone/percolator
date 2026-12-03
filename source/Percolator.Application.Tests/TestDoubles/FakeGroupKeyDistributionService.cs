using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class FakeGroupKeyDistributionService : IGroupKeyDistributionService
{
    public int EnsureCallCount { get; private set; }
    public int InvalidateCallCount { get; private set; }
    public int ProcessInboundCallCount { get; private set; }
    public GroupChannel? LastEnsureGroup { get; private set; }
    public DomainResult ResultToReturn { get; set; } = DomainResult.Success();

    public ValueTask<DomainResult> EnsureSenderKeyDistributedAsync(
        GroupChannel group,
        PublicIdentityId senderId,
        CancellationToken ct = default)
    {
        EnsureCallCount++;
        LastEnsureGroup = group;
        return ValueTask.FromResult(ResultToReturn);
    }

    public ValueTask<DomainResult> InvalidateSenderKeyAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        CancellationToken ct = default)
    {
        InvalidateCallCount++;
        return ValueTask.FromResult(ResultToReturn);
    }

    public ValueTask<DomainResult> ProcessInboundDistributionAsync(
        InboundPayloadContext context,
        CancellationToken ct = default)
    {
        ProcessInboundCallCount++;
        return ValueTask.FromResult(ResultToReturn);
    }
}
