// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

/// <summary>
/// Cross-platform OS/in-app notification dispatch surface ([DESK-14]). Lives in the Stage-1
/// container (usable pre-unlock) and is forwarded live into the Stage-2 session container.
/// </summary>
public interface IPlatformNotificationBridge
{
    /// <summary>
    /// Shows a message notification — in-app toast when the shell window is up plus a
    /// best-effort OS dispatch. Bodies are generic (no decrypted content) to preserve
    /// lock-screen metadata privacy.
    /// </summary>
    Task ShowMessageNotificationAsync(
        string title,
        string body,
        PublicIdentityId personaId,
        PublicIdentityId? relayId,
        ChannelId channelId,
        CancellationToken ct = default);
}
