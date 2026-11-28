using System;
using Grpc.Net.Client;
using Percolator.Domain.Common;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.Transport;
using Percolator.Simulator.Features.Chaos;
using Percolator.Simulator.Features.Telemetry;

namespace Percolator.Simulator.Features.Topology;

public sealed class SimulatorPeerGrpcChannelFactory : IPeerGrpcChannelFactory
{
    private readonly PeerGrpcChannelFactory _inner;

    public int ActiveChannelCount => _inner.ActiveChannelCount;

    public SimulatorPeerGrpcChannelFactory(
        PeerGrpcChannelFactoryOptions options,
        IProtocolTelemetrySink? telemetrySink,
        string clientLabel,
        INetworkControlPolicyProvider? chaosPolicy,
        TimeProvider? timeProvider = null)
    {
        _inner = new PeerGrpcChannelFactory(options, new SystemDateTimeProvider());
    }

    public GrpcChannel GetOrCreateChannel(Uri address, ChannelPoolKind poolKind = ChannelPoolKind.Unauthenticated)
    {
        return _inner.GetOrCreateChannel(address, poolKind);
    }

    public void InvalidateChannel(Uri address, ChannelPoolKind poolKind = ChannelPoolKind.Unauthenticated)
    {
        _inner.InvalidateChannel(address, poolKind);
    }

    public int EvictIdleChannels()
    {
        return _inner.EvictIdleChannels();
    }

    public int GetActiveChannelCount(ChannelPoolKind poolKind)
    {
        return _inner.GetActiveChannelCount(poolKind);
    }

    public void Dispose()
    {
        _inner.Dispose();
    }
}
