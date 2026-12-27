// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Shell.Services;

/// <summary>
/// Launches the "Share My Invitation" dialog for the active persona — shared by the persona
/// profile drawer and the quick-switcher command surface ([DESK-14]).
/// </summary>
public interface IShareInvitationLauncher
{
    /// <summary>Gathers the persona's identity key + linked relays, then opens the dialog.</summary>
    Task ShowAsync(CancellationToken ct = default);
}
