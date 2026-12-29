namespace Percolator.Application.Hosting;

using System.Collections.Generic;

/// <summary>
/// Shared mutable context threaded through a lifecycle run. Carries only the
/// stack of started components — no <see cref="System.IServiceProvider"/>, no
/// options bundle.
/// </summary>
public sealed class RelayLifecycleContext
{
    public Stack<ILifecycleHandle> StartedComponents { get; } = new();
}
