using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Domain.Channels.Ports;

/// <summary>
/// Resolves the authoritative relay endpoint for a channel: the channel's anchored
/// <c>RelayIdentityId</c> maps to the persisted registration endpoint, falling back to
/// the channel's <c>RelayEndpoint</c> dial hint. All relay coordination dials inside a
/// transfer (swarm announce/unregister, transfer credential, pipe connect, blob fetch)
/// target this resolution — never a peer-supplied URI.
/// </summary>
public interface IChannelRelayLookup
{
    ValueTask<DomainResult<RelayEndpoint>> ResolveRelayAsync(ChannelId channelId, CancellationToken ct = default);
}
