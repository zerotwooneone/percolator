namespace Percolator.Application.Hosting;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

/// <summary>
/// Best-effort reverse-order teardown shared by the startup rollback path and
/// <see cref="RelayShutdownWorkflow"/>: pops every pushed
/// <see cref="ILifecycleHandle"/> and stops it. A teardown fault is logged; the
/// unwind continues and never aborts remaining teardown.
/// </summary>
internal static class LifecycleTeardown
{
    public static async Task UnwindAsync(
        Stack<ILifecycleHandle> startedComponents,
        ILogger? logger,
        CancellationToken ct)
    {
        while (startedComponents.Count > 0)
        {
            var handle = startedComponents.Pop();
            try
            {
                await handle.StopAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger?.LogWarning(
                    ex,
                    "Lifecycle teardown fault while stopping {ComponentType}.",
                    handle.GetType().Name);
            }
        }
    }
}
