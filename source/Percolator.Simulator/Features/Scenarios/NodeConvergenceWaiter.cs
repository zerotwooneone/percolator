namespace Percolator.Simulator.Features.Scenarios;

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Percolator.Simulator.Features.Nodes;
using R3;

/// <summary>
/// Event-driven convergence waits for scenario/preset runners. Subscribes to the node's
/// domain event stream BEFORE the initial condition check so no event is missed, then
/// re-evaluates on every wake. Contains no Task.Delay — conditions are polled only in
/// response to observable protocol events (plus the timeout cancellation).
/// </summary>
internal static class NodeConvergenceWaiter
{
    public static async Task WaitUntilPersonaAsync(
        IPersonaNodeFacade persona,
        Func<CancellationToken, Task<bool>> condition,
        TimeSpan timeout,
        string description,
        CancellationToken ct = default)
    {
        await WaitUntilAsync(
            persona.Events,
            condition,
            timeout,
            () => $"Timed out after {timeout.TotalSeconds:F1}s waiting for persona '{persona.DisplayName}': {description}",
            ct).ConfigureAwait(false);
    }

    public static async Task WaitUntilExchangeAsync(
        IExchangeNodeFacade exchange,
        Func<CancellationToken, Task<bool>> condition,
        TimeSpan timeout,
        string description,
        CancellationToken ct = default)
    {
        await WaitUntilAsync(
            exchange.Events,
            condition,
            timeout,
            () => $"Timed out after {timeout.TotalSeconds:F1}s waiting for exchange '{exchange.DisplayName}': {description}",
            ct).ConfigureAwait(false);
    }

    internal static Task WaitUntilAsync<TEvent>(
        Observable<TEvent> events,
        Func<CancellationToken, Task<bool>> condition,
        TimeSpan timeout,
        string description,
        CancellationToken ct = default)
        => WaitUntilAsync(events, condition, timeout, () => description, ct);

    internal static async Task WaitUntilAsync<TEvent>(
        Observable<TEvent> events,
        Func<CancellationToken, Task<bool>> condition,
        TimeSpan timeout,
        Func<string> timeoutMessage,
        CancellationToken ct)
    {
        var wake = Channel.CreateBounded<bool>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        // Subscribe before the initial check to prevent missed-event races.
        using var subscription = events.Subscribe(_ => wake.Writer.TryWrite(true));

        try
        {
            if (await condition(linkedCts.Token).ConfigureAwait(false))
            {
                return;
            }

            while (await wake.Reader.WaitToReadAsync(linkedCts.Token).ConfigureAwait(false))
            {
                while (wake.Reader.TryRead(out _))
                {
                }

                if (await condition(linkedCts.Token).ConfigureAwait(false))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException(timeoutMessage());
        }
    }
}
