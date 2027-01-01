// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using R3;

/// <summary>
/// Per-conversation pin state shared by the conversation list and any future pinning surface.
/// Persisted as an app-setting keyed by owner + channel — mirrors <see cref="IConversationMuteStateService"/>.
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

    Task SetPinnedAsync(PublicIdentityId ownerId, ChannelId channelId, bool isPinned, CancellationToken ct = default);
}
