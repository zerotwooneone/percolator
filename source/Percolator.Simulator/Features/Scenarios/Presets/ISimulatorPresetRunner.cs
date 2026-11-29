namespace Percolator.Simulator.Features.Scenarios.Presets;

using System.Threading;
using System.Threading.Tasks;

public interface ISimulatorPresetRunner
{
    Task RunSymmetric1To1Async(CancellationToken ct = default);
    Task RunMultiExchangeOption3AAsync(CancellationToken ct = default);
    Task RunOfflineBufferingAndRecoveryAsync(CancellationToken ct = default);
    Task RunGroupV2EpochRotationAsync(CancellationToken ct = default);
}
