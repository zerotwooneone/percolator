namespace Percolator.Infrastructure.Tests.Plugins.BlobStorage;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Plugins.BlobStorage;

[TestFixture]
public sealed class ChannelRelayResolverTests
{
    [Test]
    public async Task ResolveRelayForChannelAsync_WhenNotRegistered_AndLookupMisses_ReturnsDefaultEndpoint()
    {
        // Arrange
        var defaultEndpoint = RelayEndpoint.Create("default.relay.net:5100").Value!;
        var resolver = new ChannelRelayResolver(new FakeChannelRelayLookup(), defaultEndpoint);
        var channelId = ChannelId.New();

        // Act
        var resolved = await resolver.ResolveRelayForChannelAsync(channelId);

        // Assert
        resolved.Should().Be(defaultEndpoint);
    }

    [Test]
    public async Task ResolveRelayForChannelAsync_WhenLookupResolves_ReturnsLookupEndpoint()
    {
        // Arrange
        var defaultEndpoint = RelayEndpoint.Create("default.relay.net:5100").Value!;
        var channelEndpoint = RelayEndpoint.Create("channel.relay.net:5120").Value!;
        var lookup = new FakeChannelRelayLookup();
        var channelId = ChannelId.New();
        lookup.SetRelay(channelId, channelEndpoint);
        var resolver = new ChannelRelayResolver(lookup, defaultEndpoint);

        // Act
        var resolved = await resolver.ResolveRelayForChannelAsync(channelId);

        // Assert
        resolved.Should().Be(channelEndpoint);
    }

    [Test]
    public async Task ResolveRelayForChannelAsync_WhenRegistered_MapOverridesLookup()
    {
        // Arrange
        var channelId = ChannelId.New();
        var lookup = new FakeChannelRelayLookup();
        lookup.SetRelay(channelId, RelayEndpoint.Create("lookup.relay.net:5130").Value!);
        var registered = RelayEndpoint.Create("channel.relay.net:5120").Value!;
        var resolver = new ChannelRelayResolver(lookup);

        // Act
        resolver.RegisterRelayForChannel(channelId, registered);
        var resolved = await resolver.ResolveRelayForChannelAsync(channelId);

        // Assert
        resolved.Should().Be(registered);
    }

    [Test]
    public async Task ResolveRelayForChannelAsync_WhenNothingResolves_ReturnsNull()
    {
        // Arrange
        var resolver = new ChannelRelayResolver(new FakeChannelRelayLookup());
        var channelId = ChannelId.New();

        // Act
        var resolved = await resolver.ResolveRelayForChannelAsync(channelId);

        // Assert
        resolved.Should().BeNull();
    }

    [Test]
    public async Task RegisterRelayForChannel_OverwritingExisting_UpdatesEndpoint()
    {
        // Arrange
        var initialEndpoint = RelayEndpoint.Create("initial.relay.net:5140").Value!;
        var updatedEndpoint = RelayEndpoint.Create("updated.relay.net:5150").Value!;
        var resolver = new ChannelRelayResolver(new FakeChannelRelayLookup());
        var channelId = ChannelId.New();

        // Act
        resolver.RegisterRelayForChannel(channelId, initialEndpoint);
        resolver.RegisterRelayForChannel(channelId, updatedEndpoint);
        var resolved = await resolver.ResolveRelayForChannelAsync(channelId);

        // Assert
        resolved.Should().Be(updatedEndpoint);
    }

    [Test]
    public async Task ConcurrentAccess_HandlesParallelRegistrationsAndResolutions()
    {
        // Arrange
        var resolver = new ChannelRelayResolver(new FakeChannelRelayLookup(), RelayEndpoint.Create("default.relay.net:5100").Value!);
        var channels = Enumerable.Range(0, 100).Select(_ => ChannelId.New()).ToList();

        // Act
        var tasks = channels.Select((channelId, index) => Task.Run(async () =>
        {
            var endpoint = RelayEndpoint.Create($"node-{index}.relay.net:{5100 + index}").Value!;
            resolver.RegisterRelayForChannel(channelId, endpoint);
            var resolved = await resolver.ResolveRelayForChannelAsync(channelId);
            resolved.Should().Be(endpoint);
        }));

        await Task.WhenAll(tasks);
    }

    private sealed class FakeChannelRelayLookup : IChannelRelayLookup
    {
        private readonly Dictionary<ChannelId, RelayEndpoint> _relays = new();

        public void SetRelay(ChannelId channelId, RelayEndpoint endpoint) => _relays[channelId] = endpoint;

        public ValueTask<DomainResult<RelayEndpoint>> ResolveRelayAsync(ChannelId channelId, CancellationToken ct = default) =>
            ValueTask.FromResult(_relays.TryGetValue(channelId, out var endpoint)
                ? DomainResult<RelayEndpoint>.Success(endpoint)
                : DomainResult<RelayEndpoint>.Failure(new DomainError("CHANNEL_RELAY_UNAVAILABLE", "No relay anchored.")));
    }
}
