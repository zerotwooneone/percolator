namespace Percolator.Desktop.Common.Services;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using R3;

public enum MuteDurationPreset
{
    Off = 0,
    OneHour = 1,
    EightHours = 2,
    OneDay = 3,
    SevenDays = 4,
    Always = 5
}

/// <summary>
/// Per-conversation mute state shared by the inspector and (later) notification gating.
/// Persisted as an app-setting keyed by owner + channel.
/// </summary>
public interface IConversationMuteStateService
{
    /// <summary>
    /// Fires after <see cref="SetMuteAsync"/> persists a new mute state. Subscribers
    /// (e.g. <c>ConversationStateService</c>) use it to update canonical view state —
    /// it fires on the <see cref="SetMuteAsync"/> call path, which is not UI-affine.
    /// </summary>
    Observable<ConversationMuteChanged> ConversationMuteChanged { get; }

    /// <summary>Current mute state for the conversation; <see cref="ConversationMuteState.Off"/> when unset or the stored value is corrupt.</summary>
    Task<ConversationMuteState> GetMuteStateAsync(PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default);

    Task<bool> IsMutedAsync(PublicIdentityId ownerId, ChannelId channelId, DateTimeOffset nowUtc, CancellationToken ct = default);

    Task SetMuteAsync(PublicIdentityId ownerId, ChannelId channelId, MuteDurationPreset preset, DateTimeOffset nowUtc, CancellationToken ct = default);
}
