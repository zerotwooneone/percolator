using System;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Percolator.Simulator.Features.Chaos;

public interface INetworkControlPolicyProvider
{
    bool IsTrafficPaused { get; }
    int LatencyMs { get; }
    int JitterMs { get; }
    int PacketDropPercent { get; }
    Task WaitIfPausedAsync(CancellationToken ct = default);
}

public sealed class NetworkControlGrpcInterceptor : Interceptor
{
    private readonly INetworkControlPolicyProvider _policy;
    private readonly TimeProvider _timeProvider;
    private readonly Random _random = new();

    public NetworkControlGrpcInterceptor(
        INetworkControlPolicyProvider policy,
        TimeProvider? timeProvider = null)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        async Task<TResponse> ProcessAsync()
        {
            // 1. Pause Gate
            if (_policy.IsTrafficPaused)
            {
                await _policy.WaitIfPausedAsync(context.Options.CancellationToken).ConfigureAwait(false);
            }

            // 2. Packet Drop
            var dropPercent = Math.Clamp(_policy.PacketDropPercent, 0, 100);
            if (dropPercent > 0)
            {
                var roll = _random.Next(100);
                if (roll < dropPercent)
                {
                    throw new RpcException(new Status(StatusCode.Unavailable, $"[Chaos] Packet dropped simulated by chaos policy ({dropPercent}% drop rate)."));
                }
            }

            // 3. Latency & Jitter
            var baseLatency = Math.Max(0, _policy.LatencyMs);
            var jitter = Math.Max(0, _policy.JitterMs);
            var totalDelayMs = baseLatency;
            if (jitter > 0)
            {
                totalDelayMs += _random.Next(-jitter, jitter + 1);
            }

            if (totalDelayMs > 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, totalDelayMs)), _timeProvider, context.Options.CancellationToken).ConfigureAwait(false);
            }

            // 4. Dispatch Call
            var call = continuation(request, context);
            return await call.ResponseAsync.ConfigureAwait(false);
        }

        var callInstance = continuation(request, context);
        return new AsyncUnaryCall<TResponse>(
            ProcessAsync(),
            callInstance.ResponseHeadersAsync,
            callInstance.GetStatus,
            callInstance.GetTrailers,
            callInstance.Dispose);
    }
}
