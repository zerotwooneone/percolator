namespace Percolator.Simulator.Features.TelemetryDock;

using System;
using Percolator.Simulator.Features.Telemetry;

public sealed class TelemetryEventItemModel
{
    public Guid EventId { get; }
    public DateTimeOffset TimestampUtc { get; }
    public string FormattedTime => TimestampUtc.ToString("HH:mm:ss.fff");
    public TelemetryCategory Category { get; }
    public string CategoryBadgeText => Category switch
    {
        TelemetryCategory.GrpcCall => "gRPC",
        TelemetryCategory.OutboxJob => "Outbox",
        TelemetryCategory.SecurityEvent => "Security",
        TelemetryCategory.ErrorAndChaos => "Chaos",
        _ => Category.ToString()
    };
    public string CategoryBadgeColor => Category switch
    {
        TelemetryCategory.GrpcCall => "#58A6FF",
        TelemetryCategory.OutboxJob => "#BC8CFF",
        TelemetryCategory.SecurityEvent => "#D29922",
        TelemetryCategory.ErrorAndChaos => "#F85149",
        _ => "#8B949E"
    };
    public string SourceLabel { get; }
    public string DestinationLabel { get; }
    public TelemetryChannelPool ChannelPool { get; }
    public string PoolBadgeText => ChannelPool switch
    {
        TelemetryChannelPool.Authenticated => "AUTH",
        TelemetryChannelPool.Unauthenticated => "UNAUTH",
        TelemetryChannelPool.GroupRelay => "GROUP",
        TelemetryChannelPool.Internal => "INT",
        _ => ChannelPool.ToString()
    };
    public string PoolBadgeColor => ChannelPool switch
    {
        TelemetryChannelPool.Authenticated => "#3FB950",
        TelemetryChannelPool.Unauthenticated => "#8B949E",
        TelemetryChannelPool.GroupRelay => "#D29922",
        TelemetryChannelPool.Internal => "#6E7681",
        _ => "#8B949E"
    };
    public string RpcOrEventName { get; }
    public string TargetOrPayloadId { get; }
    public string StatusText { get; }
    public bool IsError { get; }
    public string StatusColor => IsError ? "#F85149" : "#3FB950";
    public double DurationMs { get; }
    public string FormattedDuration => DurationMs > 0 ? $"{DurationMs:F1}ms" : "-";
    public string? RawDetailsJson { get; }
    public string? RawPayloadHexPreview { get; }

    public TelemetryEventItemModel(ProtocolTelemetryEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        EventId = evt.EventId;
        TimestampUtc = evt.TimestampUtc;
        Category = evt.Category;
        SourceLabel = string.IsNullOrEmpty(evt.SourceLabel) ? "Unknown" : evt.SourceLabel;
        DestinationLabel = string.IsNullOrEmpty(evt.DestinationLabel) ? "Unknown" : evt.DestinationLabel;
        ChannelPool = evt.ChannelPool;
        RpcOrEventName = evt.RpcOrEventName;
        TargetOrPayloadId = evt.TargetOrPayloadId;
        StatusText = evt.StatusText;
        IsError = evt.IsError;
        DurationMs = evt.DurationMs;
        RawDetailsJson = evt.RawDetailsJson;
        RawPayloadHexPreview = evt.RawPayloadHexPreview;
    }
}
