namespace Percolator.Application.Hosting;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

/// <summary>
/// Pops <see cref="RelayLifecycleContext.StartedComponents"/> in reverse order,
/// best-effort: a teardown fault is logged — the unwind continues and never
/// aborts remaining teardown.
/// </summary>
public sealed class RelayShutdownWorkflow
{
    private readonly ILogger<RelayShutdownWorkflow> _logger;

    public RelayShutdownWorkflow(ILogger<RelayShutdownWorkflow> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public Task RunAsync(RelayLifecycleContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return LifecycleTeardown.UnwindAsync(context.StartedComponents, _logger, ct);
    }
}
