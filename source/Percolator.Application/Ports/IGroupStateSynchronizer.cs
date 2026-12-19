using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

public interface IGroupStateSynchronizer
{
    ValueTask<DomainResult> ReconcileFromRelayAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        CancellationToken ct = default);
}
