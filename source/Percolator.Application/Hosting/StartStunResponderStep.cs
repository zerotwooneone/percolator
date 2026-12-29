namespace Percolator.Application.Hosting;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;

/// <summary>
/// Starts the STUN binding responder via <see cref="IStunResponderPort"/> and
/// pushes a stoppable handle for it.
/// </summary>
public sealed class StartStunResponderStep : IRelayLifecycleStep
{
    private readonly IStunResponderPort _stunResponder;

    public StartStunResponderStep(IStunResponderPort stunResponder)
    {
        ArgumentNullException.ThrowIfNull(stunResponder);
        _stunResponder = stunResponder;
    }

    public string Name => "StartStunResponder";

    public async Task<DomainResult> ExecuteAsync(
        RelayLifecycleContext context,
        CancellationToken ct = default)
    {
        await _stunResponder.StartAsync(ct).ConfigureAwait(false);
        context.StartedComponents.Push(new StunHandle(_stunResponder));
        return DomainResult.Success();
    }

    private sealed class StunHandle : ILifecycleHandle
    {
        private readonly IStunResponderPort _port;

        public StunHandle(IStunResponderPort port)
        {
            _port = port;
        }

        public Task StopAsync(CancellationToken ct = default) => _port.StopAsync(ct);
    }
}
