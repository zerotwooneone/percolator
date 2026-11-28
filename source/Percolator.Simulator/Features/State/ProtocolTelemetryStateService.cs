// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.
namespace Percolator.Simulator.Features.State;

using System;
using ObservableCollections;
using Percolator.Simulator.Features.Telemetry;
using R3;

public sealed class ProtocolTelemetryStateService : IProtocolTelemetryStateService
{
    private const int MaxEvents = 5000;
    private readonly ObservableList<ProtocolTelemetryEvent> _events = new();
    private readonly Subject<ProtocolTelemetryEvent> _eventRecorded = new();
    private readonly object _lock = new();
    private bool _disposed;

    public IReadOnlyObservableList<ProtocolTelemetryEvent> Events => _events;
    public Observable<ProtocolTelemetryEvent> EventRecorded => _eventRecorded;

    public void Record(ProtocolTelemetryEvent telemetryEvent)
    {
        if (telemetryEvent == null) return;

        lock (_lock)
        {
            if (_disposed) return;

            if (_events.Count >= MaxEvents)
            {
                // Amortized batch trim (10%) to prevent continuous O(N) array copying on every packet
                var trimCount = Math.Min(MaxEvents / 10, _events.Count);
                for (var i = 0; i < trimCount; i++)
                {
                    _events.RemoveAt(0);
                }
            }
            _events.Add(telemetryEvent);
        }

        // Out-of-lock reactive notification per [UISS-004]
        _eventRecorded.OnNext(telemetryEvent);
    }

    public void Clear()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _events.Clear();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _events.Clear();
        }

        _eventRecorded.OnCompleted();
        _eventRecorded.Dispose();
    }
}
