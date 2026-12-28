using System;
using System.Threading.Tasks;
using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Percolator.Simulator.Features.Telemetry;

public sealed class SimulatorGrpcTelemetryServerInterceptor : Interceptor
{
    private readonly IProtocolTelemetrySink _sink;
    private readonly string _serverNodeLabel;
    private readonly TimeProvider _timeProvider;

    public SimulatorGrpcTelemetryServerInterceptor(
        IProtocolTelemetrySink sink,
        string serverNodeLabel,
        TimeProvider? timeProvider = null)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _serverNodeLabel = serverNodeLabel ?? throw new ArgumentNullException(nameof(serverNodeLabel));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        var startTime = _timeProvider.GetTimestamp();
        var eventId = Guid.NewGuid();
        var timestamp = _timeProvider.GetUtcNow();
        var peer = context.Peer ?? "UnknownPeer";
        var methodName = context.Method;

        try
        {
            var response = await continuation(request, context).ConfigureAwait(false);
            var elapsedMs = _timeProvider.GetElapsedTime(startTime).TotalMilliseconds;
            _sink.Record(new ProtocolTelemetryEvent(
                eventId,
                timestamp,
                TelemetryCategory.GrpcCall,
                peer,
                _serverNodeLabel,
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
                peer,
                _serverNodeLabel,
                TelemetryChannelPool.Authenticated,
                methodName,
                request?.GetType().Name ?? "Request",
                $"Server RPC Failed: {ex.StatusCode}",
                IsError: !IsExpectedRejection(ex.StatusCode),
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
                peer,
                _serverNodeLabel,
                TelemetryChannelPool.Authenticated,
                methodName,
                request?.GetType().Name ?? "Request",
                $"Server Exception: {ex.Message}",
                IsError: true,
                elapsedMs));
            throw;
        }
    }

    // Statuses in the "understood and rejected by policy" family are valid protocol
    // outcomes (e.g. an evicted member's FetchGroupState probing for eviction), not
    // malfunctions — they stay recorded but do not count as session errors.
    private static bool IsExpectedRejection(StatusCode statusCode) => statusCode switch
    {
        StatusCode.Unauthenticated or StatusCode.PermissionDenied or StatusCode.NotFound
            or StatusCode.AlreadyExists or StatusCode.FailedPrecondition => true,
        _ => false,
    };
}
