// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using R3;

/// <summary>
/// Per-conversation pin state shared by the conversation list and any future pinning surface.
/// Persisted as a single JSON <c>Guid[]</c> app-setting per persona — mirrors
/// <see cref="IConversationMuteStateService"/>'s event contract but batches the read.
/// </summary>
public interface IConversationPinStateService
{
    /// <summary>
    /// Fires after <see cref="SetPinnedAsync"/> persists a new pin state. Subscribers
    /// (e.g. <c>ConversationStateService</c>) use it to update canonical view state —
    /// it fires on the <see cref="SetPinnedAsync"/> call path, which is not UI-affine.
    /// </summary>
    Observable<ConversationPinChanged> ConversationPinChanged { get; }

    /// <summary>Current pin state for the conversation; <c>false</c> when unset.</summary>
    Task<bool> IsPinnedAsync(PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default);

    /// <summary>
    /// All pinned conversation ids for the persona in a single read — the canonical
    /// list is persisted as one JSON <c>Guid[]</c> app-setting, so consumers projecting
    /// the whole list take this once instead of one read per conversation.
    /// </summary>
    Task<IReadOnlySet<ChannelId>> GetPinnedChannelsAsync(PublicIdentityId ownerId, CancellationToken ct = default);

    Task SetPinnedAsync(PublicIdentityId ownerId, ChannelId channelId, bool isPinned, CancellationToken ct = default);
}
