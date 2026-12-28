// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Transports.Services;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;

/// <summary>
/// Pending-Requests command facade. Singleton; executes scoped Application services
/// inside an inner scope so <see cref="PendingRequestsPanelViewModel"/> stays free of
/// scoped dependencies and can be injected into the root-resolved shell ([VM-003]).
/// All methods take the persona explicitly — no ambient persona state.
/// </summary>
public interface IPendingRequestActionService
{
    /// <summary>True when the persona has already linked the relay at <paramref name="endpoint"/>.</summary>
    Task<bool> IsRelayLinkedForPersonaAsync(
        PublicIdentityId personaId, RelayEndpoint endpoint, CancellationToken ct = default);

    /// <summary>Links + bootstraps a remote relay for the persona (mailbox provisioning + pre-key bundle).</summary>
    Task<DomainResult<RelayDirectoryEntry>> LinkRemoteRelayAsync(
        PublicIdentityId personaId, RelayEndpoint endpoint, CancellationToken ct = default);

    /// <summary>Finds the persona's direct channel to <paramref name="peerId"/>, or null when none exists.</summary>
    Task<ConversationSummaryReadModel?> FindDirectChannelForPeerAsync(
        PublicIdentityId personaId, PublicIdentityId peerId, ulong timestampMs, CancellationToken ct = default);
}
