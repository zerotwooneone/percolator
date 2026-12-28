// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

using System;
using System.Threading;
using System.Threading.Tasks;
using R3;

/// <summary>
/// Session-singleton theme state. Applies <see cref="AppTheme"/> to
/// <c>Application.Current.RequestedThemeVariant</c> and persists the selection under
/// <see cref="Percolator.Application.Ports.VaultSettingKeys.Theme"/>.
/// </summary>
public interface IThemeService : IDisposable
{
    /// <summary>The currently applied theme.</summary>
    ReadOnlyReactiveProperty<AppTheme> Current { get; }

    /// <summary>Applies the theme and persists it. Persistence failures are logged, not thrown.</summary>
    /// <returns>
    /// True when the selection also persisted; false when it applied in-memory only —
    /// callers surface that to the user since the choice silently resets next session.
    /// </returns>
    Task<bool> SetThemeAsync(AppTheme theme, CancellationToken ct = default);

    /// <summary>Reads the persisted key and applies it; unknown or missing values fall back to Dark.</summary>
    Task RestoreAsync(CancellationToken ct = default);
}
