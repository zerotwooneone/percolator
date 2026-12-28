// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Startup.Services;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Desktop.Features.Startup.Models;

/// <summary>Resolved auto-start plan: the flagged persona plus its exchange launches.</summary>
/// <param name="Persona">The single persona flagged for auto-start.</param>
/// <param name="Exchanges">
/// Bound leases + started endpoints for the persisted exchange selection — <c>null</c> when a
/// selected exchange could not acquire any port (caller surfaces the conflict on the gate).
/// </param>
public sealed record AutoStartLaunchPlan(
    PersonaLaunchDescriptor Persona,
    IReadOnlyList<ExchangeLaunchDescriptor>? Exchanges);

/// <summary>
/// Session-scoped planner for the single-persona auto-start path: resolves the flagged
/// persona and rebuilds the persisted exchange launch selection into port leases +
/// descriptors with endpoints started. Resolved through the session container at the
/// window-handoff composition seam so startup ViewModels never touch
/// <c>session.Services</c> themselves.
/// </summary>
public interface IExchangeLaunchPlanner
{
    /// <summary>
    /// Returns the auto-start plan, or <c>null</c> when no persona is flagged for auto-start
    /// (exactly one must be flagged — zero or several both yield <c>null</c>).
    /// </summary>
    Task<AutoStartLaunchPlan?> ResolveAutoStartAsync(CancellationToken ct = default);
}
