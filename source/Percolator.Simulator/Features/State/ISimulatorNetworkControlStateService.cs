// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.
namespace Percolator.Simulator.Features.State;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Simulator.Features.Chaos;
using Percolator.Simulator.Features.State.Models;
using R3;

public interface ISimulatorNetworkControlStateService : INetworkControlPolicyProvider, IDisposable
{
    new ReadOnlyReactiveProperty<bool> IsTrafficPaused { get; }
    ReadOnlyReactiveProperty<NetworkChaosProfile> ChaosProfile { get; }
    ReadOnlyReactiveProperty<DateTimeOffset> VirtualUtcNow { get; }

    void ToggleTrafficPause();
    void SetChaosProfile(NetworkChaosProfile profile);
    void ResetFaults();
    Task AdvanceVirtualTimeAsync(TimeSpan delta, CancellationToken ct = default);
}
