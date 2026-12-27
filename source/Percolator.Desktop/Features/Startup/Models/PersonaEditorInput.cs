using Percolator.Domain.Identities;

namespace Percolator.Desktop.Features.Startup.Models;

/// <summary>
/// Input parameters for configuring the Create/Edit Persona dialog.
/// </summary>
public sealed record PersonaEditorInput(
    bool IsEdit,
    string? DisplayName = null,
    int? PreferredPort = null,
    PublicIdentityId? IdentityId = null,
    bool ShowPortEditor = false)
{
    public static PersonaEditorInput ForCreate(int? preferredPort = null, bool showPortEditor = false) =>
        new(false, PreferredPort: preferredPort, ShowPortEditor: showPortEditor);

    public static PersonaEditorInput ForEdit(string displayName, int preferredPort, PublicIdentityId identityId, bool showPortEditor = false) =>
        new(true, displayName, preferredPort, identityId, showPortEditor);
}
