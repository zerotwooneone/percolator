// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Startup.Services;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Single owner of the <see cref="Percolator.Application.Ports.VaultSettingKeys.SelectedExchangeIds"/>
/// persistence contract (JSON <c>Guid[]</c> of relay identity ids selected for launch at the
/// Identity Gate). Session-scoped so both the gate VM and the auto-start planner share one
/// serialization contract instead of duplicating read/parse/fallback logic.
/// </summary>
public interface IExchangeLaunchSelectionStore
{
    /// <summary>Reads the persisted launch selection; missing or corrupt values yield an empty set (logged).</summary>
    Task<IReadOnlyCollection<Guid>> LoadAsync(CancellationToken ct = default);

    /// <summary>Persists the relay identity ids currently selected for launch.</summary>
    Task SaveAsync(IReadOnlyCollection<Guid> relayIdentityIds, CancellationToken ct = default);
}
