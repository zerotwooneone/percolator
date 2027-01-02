// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;

/// <summary>
/// Session-scoped record of transfer sessions the user dismissed from the chat strip.
/// Persisted via <see cref="Percolator.Desktop.Common.Storage.IDesktopSettingsRepository"/>
/// (presentation state only) so dismissals survive restarts; pruned against live sessions.
/// </summary>
public interface ITransferDismissalService
{
    Task<IReadOnlySet<TransferSessionId>> GetDismissedAsync(CancellationToken ct = default);

    Task DismissAsync(TransferSessionId id, CancellationToken ct = default);

    /// <summary>Single atomic settings write for a batch (dismiss-all-finished).</summary>
    Task DismissManyAsync(IEnumerable<TransferSessionId> ids, CancellationToken ct = default);

    /// <summary>Drops stored ids absent from <paramref name="liveIds"/> so the value stays bounded.</summary>
    Task PruneAsync(IEnumerable<TransferSessionId> liveIds, CancellationToken ct = default);
}
