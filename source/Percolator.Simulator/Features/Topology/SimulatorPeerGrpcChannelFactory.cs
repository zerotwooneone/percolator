using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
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
    private readonly IProtocolTelemetrySink? _telemetrySink;
    private readonly string _clientLabel;
    private readonly INetworkControlPolicyProvider? _chaosPolicy;
    private readonly TimeProvider _timeProvider;

    public int ActiveChannelCount => _inner.ActiveChannelCount;

    public SimulatorPeerGrpcChannelFactory(
        PeerGrpcChannelFactoryOptions options,
        IProtocolTelemetrySink? telemetrySink,
        string clientLabel,
        INetworkControlPolicyProvider? chaosPolicy,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _telemetrySink = telemetrySink;
        _clientLabel = clientLabel ?? "Client";
        _chaosPolicy = chaosPolicy;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _inner = new PeerGrpcChannelFactory(
            options,
            new SystemDateTimeProvider(),
            CreateDecoratedChannel);
    }

    private GrpcChannel CreateDecoratedChannel(Uri address, GrpcChannelOptions options)
    {
        if (options.HttpHandler is HttpMessageHandler baseHandler)
        {
            var interceptingHandler = new SimulatorWireDelegatingHandler(
                baseHandler,
                _telemetrySink,
                _clientLabel,
                _chaosPolicy,
                _timeProvider);

            options.HttpHandler = interceptingHandler;
        }

        return GrpcChannel.ForAddress(address, options);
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

    private sealed class SimulatorWireDelegatingHandler : DelegatingHandler
    {
        private readonly IProtocolTelemetrySink? _telemetrySink;
        private readonly string _clientLabel;
        private readonly INetworkControlPolicyProvider? _chaosPolicy;
        private readonly TimeProvider _timeProvider;
        private readonly Random _random = new();

        public SimulatorWireDelegatingHandler(
            HttpMessageHandler inner,
            IProtocolTelemetrySink? telemetrySink,
            string clientLabel,
            INetworkControlPolicyProvider? chaosPolicy,
            TimeProvider timeProvider)
            : base(inner)
        {
            _telemetrySink = telemetrySink;
            _clientLabel = clientLabel;
            _chaosPolicy = chaosPolicy;
            _timeProvider = timeProvider;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var startTimestamp = _timeProvider.GetTimestamp();
            var targetHost = request.RequestUri?.Authority ?? "UnknownHost";
            var rpcMethod = request.RequestUri?.AbsolutePath ?? "/Unknown";

            // 1. Network Chaos: Traffic Pause
            if (_chaosPolicy != null && _chaosPolicy.IsTrafficPaused)
            {
                await _chaosPolicy.WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
            }

            // 2. Network Chaos: Packet Drop
            if (_chaosPolicy != null)
            {
                var dropPercent = Math.Clamp(_chaosPolicy.PacketDropPercent, 0, 100);
                if (dropPercent > 0 && _random.Next(100) < dropPercent)
                {
                    _telemetrySink?.Record(new ProtocolTelemetryEvent(
                        Guid.NewGuid(),
                        _timeProvider.GetUtcNow(),
                        TelemetryCategory.ErrorAndChaos,
                        _clientLabel,
                        targetHost,
                        TelemetryChannelPool.Authenticated,
                        rpcMethod,
                        "[Dropped Packet]",
                        "Simulated Packet Drop (Unavailable)",
                        IsError: true,
                        DurationMs: 0));

                    throw new HttpRequestException("Simulated packet drop (Unavailable)", null, System.Net.HttpStatusCode.ServiceUnavailable);
                }

                // 3. Network Chaos: Latency & Jitter
                var delayMs = _chaosPolicy.LatencyMs;
                if (_chaosPolicy.JitterMs > 0)
                {
                    delayMs += _random.Next(-_chaosPolicy.JitterMs, _chaosPolicy.JitterMs + 1);
                }
                if (delayMs > 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, delayMs)), _timeProvider, cancellationToken).ConfigureAwait(false);
                }
            }

            // 4. Send Request Downstream
            HttpResponseMessage response;
            try
            {
                response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                var elapsedMs = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
                _telemetrySink?.Record(new ProtocolTelemetryEvent(
                    Guid.NewGuid(),
                    _timeProvider.GetUtcNow(),
                    TelemetryCategory.GrpcCall,
                    _clientLabel,
                    targetHost,
                    TelemetryChannelPool.Authenticated,
                    rpcMethod,
                    "[Call Failed]",
                    ex.Message,
                    IsError: true,
                    DurationMs: elapsedMs));
                throw;
            }

            var duration = _timeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
            _telemetrySink?.Record(new ProtocolTelemetryEvent(
                Guid.NewGuid(),
                _timeProvider.GetUtcNow(),
                TelemetryCategory.GrpcCall,
                _clientLabel,
                targetHost,
                TelemetryChannelPool.Authenticated,
                rpcMethod,
                "[Call Completed]",
                response.IsSuccessStatusCode ? "OK" : response.StatusCode.ToString(),
                IsError: !response.IsSuccessStatusCode,
                DurationMs: duration));

            return response;
        }
    }
}
