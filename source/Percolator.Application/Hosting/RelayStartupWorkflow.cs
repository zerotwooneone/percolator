namespace Percolator.Application.Hosting;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Domain.Common;

/// <summary>
/// Executes the composition's ordered <see cref="IRelayLifecycleStep"/> list.
/// On a step failure (result or thrown fault) the already-started components
/// are stopped in reverse order — partial-start rollback — and the run fails
/// with <see cref="RelayLifecycleErrorCodes.StartupFailed"/>.
/// </summary>
public sealed class RelayStartupWorkflow
{
    private readonly IReadOnlyList<IRelayLifecycleStep> _steps;
    private readonly ILogger<RelayStartupWorkflow> _logger;

    public RelayStartupWorkflow(
        IReadOnlyList<IRelayLifecycleStep> steps,
        ILogger<RelayStartupWorkflow> logger)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(logger);
        _steps = steps;
        _logger = logger;
    }

    public async Task<DomainResult> RunAsync(
        RelayLifecycleContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        foreach (var step in _steps)
        {
            DomainResult stepResult;
            try
            {
                stepResult = await step.ExecuteAsync(context, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                stepResult = DomainResult.Failure(new DomainError(
                    RelayLifecycleErrorCodes.OperationCancelled,
                    "Startup cancelled."));
            }
            catch (Exception ex)
            {
                stepResult = DomainResult.Failure(new DomainError(
                    RelayLifecycleErrorCodes.StartupFailed,
                    $"Startup step '{step.Name}' threw {ex.GetType().Name}: {ex.Message}"));
            }

            if (stepResult.IsFailure)
            {
                // Rollback must complete even when the run token is already
                // cancelled — a cancelled ct would abort StopAsync on every
                // pushed handle and leak transport/STUN/host components.
                await LifecycleTeardown
                    .UnwindAsync(context.StartedComponents, _logger, CancellationToken.None)
                    .ConfigureAwait(false);

                return DomainResult.Failure(new DomainError(
                    stepResult.Error.Code,
                    $"Startup step '{step.Name}' failed: {stepResult.Error.Description}"));
            }
        }

        return DomainResult.Success();
    }
}
