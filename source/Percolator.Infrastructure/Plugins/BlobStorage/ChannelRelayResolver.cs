using Percolator.Application.Ports;

namespace Percolator.Infrastructure.Plugins.BlobStorage;

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;

public sealed class ChannelRelayResolver : IChannelRelayResolver
{
    private readonly ConcurrentDictionary<ChannelId, RelayEndpoint> _channelRelayMap = new();
    private readonly IChannelRelayLookup _channelRelayLookup;
    private readonly RelayEndpoint? _defaultRelayEndpoint;

    public ChannelRelayResolver(IChannelRelayLookup channelRelayLookup, RelayEndpoint? defaultRelayEndpoint = null)
    {
        _channelRelayLookup = channelRelayLookup ?? throw new ArgumentNullException(nameof(channelRelayLookup));
        _defaultRelayEndpoint = defaultRelayEndpoint;
    }

    public void RegisterRelayForChannel(ChannelId channelId, RelayEndpoint relayEndpoint)
    {
        ArgumentNullException.ThrowIfNull(relayEndpoint);
        _channelRelayMap[channelId] = relayEndpoint;
    }

    public async ValueTask<RelayEndpoint?> ResolveRelayForChannelAsync(ChannelId channelId, CancellationToken ct = default)
    {
        if (_channelRelayMap.TryGetValue(channelId, out var endpoint))
        {
            return endpoint;
        }

        var lookupResult = await _channelRelayLookup.ResolveRelayAsync(channelId, ct).ConfigureAwait(false);
        if (lookupResult.IsSuccess)
        {
            return lookupResult.Value;
        }

        return _defaultRelayEndpoint;
    }
}
