namespace Percolator.Application.Hosting;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;

/// <summary>
/// One ordered step of a relay host's boot sequence. Collaborators arrive via
/// constructor injection; on success the step pushes an <see cref="ILifecycleHandle"/>
/// for each started component onto <see cref="RelayLifecycleContext.StartedComponents"/>.
/// </summary>
public interface IRelayLifecycleStep
{
    string Name { get; }

    Task<DomainResult> ExecuteAsync(RelayLifecycleContext context, CancellationToken ct = default);
}
