// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System;
using System.Threading;
using System.Threading.Tasks;
using ObservableCollections;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using R3;

/// <summary>
/// Free-threaded presentation state service managing the active persona's conversation directory,
/// direct peer-to-peer chats, and relayed conversations ([UISS-001], [UISS-005]).
/// </summary>
public interface IConversationStateService : IDisposable
{
    /// <summary>
    /// Thread-safe canonical synchronized projection of conversations and pending connections.
    /// Bound to the Right Sidebar view via .ToNotifyCollectionChanged() ([UISS-005], [VM-019]).
    /// </summary>
    ISynchronizedView<ConversationSummaryModel, ConversationSummaryModel> Conversations { get; }

    /// <summary>
    /// Loads conversation snapshots from SQLite CQRS query services for the specified persona.
    /// </summary>
    Task LoadConversationsForPersonaAsync(PublicIdentityId personaId, CancellationToken ct = default);

    /// <summary>
    /// Registers or updates an established direct conversation with a peer.
    /// </summary>
    void RegisterDirectConversation(PublicIdentityId peerId, string displayName, ChannelId? channelId = null);

    /// <summary>
    /// Registers a relayed direct or group conversation in the local conversation state.
    /// </summary>
    void RegisterRelayedConversation(
        ChannelId channelId,
        string displayName,
        PublicIdentityId relayId,
        bool isGroup = false);
}

