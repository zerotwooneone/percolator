// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Navigation;

/// <summary>
/// Which surface occupies the shell's main content area.
/// </summary>
public enum MainPaneKind
{
    /// <summary>Active conversation (<see cref="ChatViewModel"/>) or the Welcome empty state.</summary>
    Conversation = 0,

    /// <summary>Quarantined inbound contact-request review pane.</summary>
    PendingRequests = 1,
}
