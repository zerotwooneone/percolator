using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Percolator.Simulator.Features.Telemetry;

public sealed class SimulatorGrpcTelemetryClientInterceptor : Interceptor
{
    private readonly IProtocolTelemetrySink _sink;
    private readonly string _clientNodeLabel;
    private readonly TimeProvider _timeProvider;

    public SimulatorGrpcTelemetryClientInterceptor(
        IProtocolTelemetrySink sink,
        string clientNodeLabel,
        TimeProvider? timeProvider = null)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _clientNodeLabel = clientNodeLabel ?? throw new ArgumentNullException(nameof(clientNodeLabel));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        var startTime = _timeProvider.GetTimestamp();
        var call = continuation(request, context);

        async Task<TResponse> AsyncResponse()
        {
            var eventId = Guid.NewGuid();
            var timestamp = _timeProvider.GetUtcNow();
            var targetHost = context.Host ?? "UnknownHost";
            var methodName = context.Method.Name;
            try
            {
                var response = await call.ResponseAsync.ConfigureAwait(false);
                var elapsedMs = _timeProvider.GetElapsedTime(startTime).TotalMilliseconds;
                _sink.Record(new ProtocolTelemetryEvent(
                    eventId,
                    timestamp,
                    TelemetryCategory.GrpcCall,
                    _clientNodeLabel,
                    targetHost,
                    TelemetryChannelPool.Authenticated,
                    methodName,
                    request?.GetType().Name ?? "Request",
                    "OK",
                    IsError: false,
                    elapsedMs));
                return response;
            }
            catch (RpcException ex)
            {
                var elapsedMs = _timeProvider.GetElapsedTime(startTime).TotalMilliseconds;
                _sink.Record(new ProtocolTelemetryEvent(
                    eventId,
                    timestamp,
                    TelemetryCategory.GrpcCall,
                    _clientNodeLabel,
                    targetHost,
                    TelemetryChannelPool.Authenticated,
                    methodName,
                    request?.GetType().Name ?? "Request",
                    $"RPC Failed: {ex.StatusCode} ({ex.Status.Detail})",
                    IsError: true,
                    elapsedMs));
                throw;
            }
            catch (Exception ex)
            {
                var elapsedMs = _timeProvider.GetElapsedTime(startTime).TotalMilliseconds;
                _sink.Record(new ProtocolTelemetryEvent(
                    eventId,
                    timestamp,
                    TelemetryCategory.GrpcCall,
                    _clientNodeLabel,
                    targetHost,
                    TelemetryChannelPool.Authenticated,
                    methodName,
                    request?.GetType().Name ?? "Request",
                    $"Exception: {ex.Message}",
                    IsError: true,
                    elapsedMs));
                throw;
            }
        }

        return new AsyncUnaryCall<TResponse>(
            AsyncResponse(),
            call.ResponseHeadersAsync,
            call.GetStatus,
            call.GetTrailers,
            call.Dispose);
    }
}
