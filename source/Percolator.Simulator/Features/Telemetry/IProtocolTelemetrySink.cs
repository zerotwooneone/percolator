using System;
using ObservableCollections;
using R3;

namespace Percolator.Simulator.Features.Telemetry;

public interface IProtocolTelemetrySink
{
    void Record(ProtocolTelemetryEvent telemetryEvent);
}

public sealed class ProtocolTelemetrySink : IProtocolTelemetrySink
{
    private readonly Subject<ProtocolTelemetryEvent> _recorded = new();

    public Observable<ProtocolTelemetryEvent> EventRecorded => _recorded;

    public void Record(ProtocolTelemetryEvent telemetryEvent)
    {
        ArgumentNullException.ThrowIfNull(telemetryEvent);
        _recorded.OnNext(telemetryEvent);
    }
}
