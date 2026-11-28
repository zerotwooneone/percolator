// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.
namespace Percolator.Simulator.Features.State;

using System;
using ObservableCollections;
using Percolator.Simulator.Features.Telemetry;
using R3;

public interface IProtocolTelemetryStateService : IProtocolTelemetrySink, IDisposable
{
    IReadOnlyObservableList<ProtocolTelemetryEvent> Events { get; }
    Observable<ProtocolTelemetryEvent> EventRecorded { get; }
    void Clear();
}
