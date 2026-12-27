namespace Percolator.Desktop.Common.Services;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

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
    /// <summary>UTC instant until which the conversation is muted; null = unmuted. MaxValue = Always.</summary>
    Task<DateTimeOffset?> GetMutedUntilAsync(PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default);

    Task<bool> IsMutedAsync(PublicIdentityId ownerId, ChannelId channelId, DateTimeOffset nowUtc, CancellationToken ct = default);

    Task SetMuteAsync(PublicIdentityId ownerId, ChannelId channelId, MuteDurationPreset preset, DateTimeOffset nowUtc, CancellationToken ct = default);
}
