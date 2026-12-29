namespace Percolator.Application.Hosting;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;

/// <summary>
/// Prepares the blind-blob chunk root before the transport serves traffic —
/// ensures the directory exists and sweeps orphaned <c>.percolator-part</c>
/// staging files. The root directory is constructor-injected by the
/// infrastructure implementation, so the port itself takes no path argument.
/// </summary>
public interface IBlobRootInitializer
{
    Task<DomainResult> InitializeAsync(CancellationToken ct = default);
}
