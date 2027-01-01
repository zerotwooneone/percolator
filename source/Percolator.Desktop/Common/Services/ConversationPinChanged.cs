// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// Raised by <see cref="IConversationPinStateService.SetPinnedAsync"/> after the new pin
/// state is persisted — lets <c>ConversationStateService</c> flip the canonical
/// <c>ConversationSummaryModel.IsPinned</c> and re-sort the list so every surface reflects
/// a pin change made anywhere.
/// </summary>
public sealed record ConversationPinChanged(
    PublicIdentityId OwnerId,
    ChannelId ChannelId,
    bool IsPinned);
