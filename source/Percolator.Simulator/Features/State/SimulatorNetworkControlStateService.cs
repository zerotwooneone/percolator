// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.
namespace Percolator.Simulator.Features.State;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Simulator.Features.Chaos;
using Percolator.Simulator.Features.RichChatAndProfiles;
using Percolator.Simulator.Features.State.Models;
using R3;

public sealed class SimulatorNetworkControlStateService : ISimulatorNetworkControlStateService
{
    private readonly IVirtualClockStateService _virtualClock;
    private readonly ReactiveProperty<bool> _isTrafficPaused = new(false);
    private readonly ReactiveProperty<NetworkChaosProfile> _chaosProfile = new(new NetworkChaosProfile());
    private readonly object _lock = new();

    private TaskCompletionSource _pauseTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    public ReadOnlyReactiveProperty<bool> IsTrafficPaused => _isTrafficPaused;
    bool INetworkControlPolicyProvider.IsTrafficPaused => _isTrafficPaused.Value;

    public ReadOnlyReactiveProperty<NetworkChaosProfile> ChaosProfile => _chaosProfile;
    public ReadOnlyReactiveProperty<DateTimeOffset> VirtualUtcNow => _virtualClock.CurrentUtcNow;

    public int LatencyMs => _chaosProfile.Value.LatencyMs;
    public int JitterMs => _chaosProfile.Value.JitterMs;
    public int PacketDropPercent => _chaosProfile.Value.PacketDropPercent;

    internal SimulatorNetworkControlStateService(IVirtualClockStateService virtualClock)
    {
        _virtualClock = virtualClock ?? throw new ArgumentNullException(nameof(virtualClock));
        _pauseTcs.TrySetResult(); // Initially unpaused
    }

    public Task WaitIfPausedAsync(CancellationToken ct = default)
    {
        Task waitTask;
        lock (_lock)
        {
            if (!_isTrafficPaused.Value)
            {
                return Task.CompletedTask;
            }
            waitTask = _pauseTcs.Task;
        }

        return waitTask.WaitAsync(ct);
    }

    public void ToggleTrafficPause()
    {
        bool newPaused;
        TaskCompletionSource? tcsToComplete = null;

        lock (_lock)
        {
            if (_disposed) return;

            newPaused = !_isTrafficPaused.Value;
            if (newPaused)
            {
                _pauseTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            else
            {
                tcsToComplete = _pauseTcs;
                _pauseTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _pauseTcs.TrySetResult();
            }
        }

        // Out-of-lock notifications per [UISS-004]
        tcsToComplete?.TrySetResult();
        _isTrafficPaused.Value = newPaused;
    }

    public void SetChaosProfile(NetworkChaosProfile profile)
    {
        var sanitized = profile != null
            ? new NetworkChaosProfile(
                Math.Max(0, profile.LatencyMs),
                Math.Clamp(profile.PacketDropPercent, 0, 100),
                Math.Max(0, profile.JitterMs))
            : new NetworkChaosProfile();

        _chaosProfile.Value = sanitized;
    }

    public void ResetFaults()
    {
        TaskCompletionSource? tcsToComplete = null;

        lock (_lock)
        {
            if (_disposed) return;

            if (_isTrafficPaused.Value)
            {
                tcsToComplete = _pauseTcs;
                _pauseTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _pauseTcs.TrySetResult();
            }
        }

        tcsToComplete?.TrySetResult();
        _isTrafficPaused.Value = false;
        _chaosProfile.Value = new NetworkChaosProfile();
    }

    public Task AdvanceVirtualTimeAsync(TimeSpan delta, CancellationToken ct = default)
    {
        return _virtualClock.AdvanceTimeAsync(delta, ct);
    }

    public void Dispose()
    {
        TaskCompletionSource? tcsToComplete = null;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;

            tcsToComplete = _pauseTcs;
        }

        tcsToComplete?.TrySetCanceled();
        _isTrafficPaused.Dispose();
        _chaosProfile.Dispose();
    }
}
