// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Transports.Services;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ObservableCollections;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using R3;

/// <summary>
/// Session-scoped UI state service owning the active persona's configured relays (post offices),
/// live connection health telemetry, and Left Rail vertical ordering ([UISS-001]).
/// </summary>
public interface IRelayStateService : IDisposable
{
    /// <summary>
    /// Synchronized read-only projection of configured relays for UI data binding ([UISS-005]).
    /// Flat list containing every linked relay regardless of folder membership — used for
    /// id lookups and per-relay telemetry writes.
    /// </summary>
    ISynchronizedView<RelayChannelModel, RelayChannelModel> Relays { get; }

    /// <summary>
    /// Root Left-Rail slots in display order — relay tiles and collapsible folders ([DESK-13]).
    /// </summary>
    ISynchronizedView<RelayRailItemModel, RelayRailItemModel> RailItems { get; }

    /// <summary>
    /// Total aggregate unread message count across all configured relays.
    /// </summary>
    ReadOnlyReactiveProperty<int> TotalRelayUnreadCount { get; }

    /// <summary>
    /// Loads or reloads the configured relays for the specified active persona using CQRS read projections ([VM-006]).
    /// </summary>
    Task LoadRelaysForPersonaAsync(PublicIdentityId personaId, CancellationToken ct = default);

    /// <summary>
    /// Adds and persists a new relay post office link for the persona and immediately updates the Left Rail.
    /// </summary>
    Task<RelayChannelModel> AddRelayAsync(PublicIdentityId personaId, RelayEndpoint endpoint, string? friendlyName = null, CancellationToken ct = default);

    /// <summary>
    /// Adds and persists a new relay post office link for the persona using a raw endpoint string and immediately updates the Left Rail.
    /// </summary>
    Task<RelayChannelModel> AddRelayAsync(PublicIdentityId personaId, string endpoint, string? friendlyName = null, CancellationToken ct = default);

    /// <summary>
    /// Removes a configured relay link for the persona and cleans up associated presentation state.
    /// </summary>
    Task RemoveRelayAsync(PublicIdentityId personaId, PublicIdentityId relayId, CancellationToken ct = default);

    /// <summary>
    /// Moves a root Left-Rail slot (relay tile or folder) to a new index and persists the layout.
    /// </summary>
    Task ReorderRailSlotsAsync(PublicIdentityId personaId, int fromIndex, int toIndex, CancellationToken ct = default);

    /// <summary>
    /// Groups two root relay tiles into a new folder inserted at the target's slot index.
    /// Returns the new folder id — <see cref="RelayFolderId.IsValid"/> is false when no
    /// folder was created.
    /// </summary>
    Task<RelayFolderId> GroupRelaysIntoFolderAsync(PublicIdentityId personaId, PublicIdentityId targetRelayId, PublicIdentityId droppedRelayId, string defaultName = "Folder", CancellationToken ct = default);

    /// <summary>
    /// Moves a relay into an existing folder at <paramref name="insertIndex"/> (append when null).
    /// An emptied source folder is dissolved.
    /// </summary>
    Task MoveRelayIntoFolderAsync(PublicIdentityId personaId, PublicIdentityId relayId, RelayFolderId folderId, int? insertIndex = null, CancellationToken ct = default);

    /// <summary>
    /// Pulls a relay out of its folder and re-inserts it as a root slot at
    /// <paramref name="targetRootIndex"/>. An emptied folder is dissolved.
    /// </summary>
    Task ExtractRelayFromFolderAsync(PublicIdentityId personaId, PublicIdentityId relayId, int targetRootIndex, CancellationToken ct = default);

    /// <summary>Renames a folder and persists the layout.</summary>
    Task RenameFolderAsync(PublicIdentityId personaId, RelayFolderId folderId, string newName, CancellationToken ct = default);

    /// <summary>Dissolves a folder, splicing its member relays back into the root slot order.</summary>
    Task UngroupFolderAsync(PublicIdentityId personaId, RelayFolderId folderId, CancellationToken ct = default);

    /// <summary>Persists a folder's expanded/collapsed state.</summary>
    Task SetFolderExpandedAsync(PublicIdentityId personaId, RelayFolderId folderId, bool isExpanded, CancellationToken ct = default);

    /// <summary>
    /// Updates the runtime connectivity and latency telemetry for an active relay.
    /// </summary>
    void UpdateRelayStatus(PublicIdentityId relayId, RelayConnectionStatus status, int latencyMs);

    /// <summary>
    /// Pushes per-relay unread aggregates onto <see cref="RelayChannelModel.UnreadCount"/>;
    /// relays absent from <paramref name="counts"/> reset to zero. Called by
    /// <c>ConversationStateService</c> whenever the conversation projection changes.
    /// </summary>
    void SetRelayUnreadCounts(IReadOnlyDictionary<PublicIdentityId, int> counts);
}
