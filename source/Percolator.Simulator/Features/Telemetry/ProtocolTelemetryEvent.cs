using System;

namespace Percolator.Simulator.Features.Telemetry;

public enum TelemetryCategory
{
    GrpcCall,
    OutboxJob,
    SecurityEvent,
    ErrorAndChaos
}

public enum TelemetryChannelPool
{
    Authenticated,
    Unauthenticated,
    GroupRelay,
    Internal
}

public sealed record ProtocolTelemetryEvent(
    Guid EventId,
    DateTimeOffset TimestampUtc,
    TelemetryCategory Category,
    string SourceLabel,
    string DestinationLabel,
    TelemetryChannelPool ChannelPool,
    string RpcOrEventName,
    string TargetOrPayloadId,
    string StatusText,
    bool IsError,
    double DurationMs,
    string? RawDetailsJson = null,
    string? RawPayloadHexPreview = null);
