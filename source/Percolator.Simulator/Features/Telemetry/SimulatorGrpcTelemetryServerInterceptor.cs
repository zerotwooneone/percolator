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
                IsError: !IsExpectedRejection(methodName, ex.StatusCode),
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

    // Only explicitly documented (method, status) policy rejections are valid protocol
    // outcomes — an evicted member's FetchGroupState is how eviction is detected —
    // so they stay recorded but do not count as session errors. Every other RPC
    // failure (including PermissionDenied elsewhere, Unauthenticated, NotFound,
    // FailedPrecondition) still trips AssertZeroErrors.
    private static bool IsExpectedRejection(string methodName, StatusCode statusCode) =>
        statusCode == StatusCode.PermissionDenied && methodName.EndsWith("/FetchGroupState");
}
