namespace Percolator.Application.Hosting;

using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Stoppable token of a component a lifecycle step started. Steps push one onto
/// <see cref="RelayLifecycleContext.StartedComponents"/> on success; the shutdown
/// workflow (or startup rollback) pops it in reverse order and calls
/// <see cref="StopAsync"/>.
/// </summary>
public interface ILifecycleHandle
{
    Task StopAsync(CancellationToken ct = default);
}
