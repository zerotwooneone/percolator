namespace Percolator.Simulator.Features.RichChatAndProfiles;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Simulator.Features.Logging;
using R3;

internal sealed class VirtualClockStateService : IVirtualClockStateService, IDisposable
{
    private readonly ReactiveProperty<DateTimeOffset> _currentTime;
    private readonly SemaphoreSlim _advanceGate = new(1, 1);
    private readonly ISimulatorLogSink _logSink;

    public ReadOnlyReactiveProperty<DateTimeOffset> CurrentUtcNow => _currentTime;
    public DateTimeOffset UtcNow => _currentTime.Value;

    public VirtualClockStateService(ISimulatorLogSink logSink)
    {
        _logSink = logSink ?? throw new ArgumentNullException(nameof(logSink));
        _currentTime = new ReactiveProperty<DateTimeOffset>(DateTimeOffset.UtcNow);
    }

    public void AdvanceTime(TimeSpan delta)
    {
        _ = AdvanceTimeAsync(delta);
    }

    public async Task AdvanceTimeAsync(TimeSpan delta, CancellationToken ct = default)
    {
        await _advanceGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var newTime = _currentTime.Value.Add(delta);
            _currentTime.Value = newTime;

            _logSink.Log(new SimulatorLogEntry(
                newTime,
                LogLevel.Information,
                "VirtualClock",
                null,
                "TimeAcceleration",
                $"Virtual clock advanced by {delta}. Current simulated UTC: {newTime:yyyy-MM-dd HH:mm:ss}"));
        }
        finally
        {
            _advanceGate.Release();
        }
    }

    public void Reset()
    {
        _ = ResetAsync();
    }

    public async Task ResetAsync(CancellationToken ct = default)
    {
        await _advanceGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            _currentTime.Value = now;
            _logSink.Log(new SimulatorLogEntry(
                now,
                LogLevel.Information,
                "VirtualClock",
                null,
                "Reset",
                $"Virtual clock reset to real UTC: {now:yyyy-MM-dd HH:mm:ss}"));
        }
        finally
        {
            _advanceGate.Release();
        }
    }

    public void Dispose()
    {
        _currentTime.Dispose();
        _advanceGate.Dispose();
    }
}
