// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// Raised by <see cref="IConversationMuteStateService.SetMuteAsync"/> after the new mute
/// state is persisted — lets <c>ConversationStateService</c> flip the canonical
/// <c>ConversationSummaryModel.IsMuted</c> so every surface (inspector preset combo,
/// sidebar toggle) reflects a mute change made anywhere.
/// </summary>
public sealed record ConversationMuteChanged(
    PublicIdentityId OwnerId,
    ChannelId ChannelId,
    ConversationMuteState State);
