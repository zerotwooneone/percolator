namespace Percolator.Desktop.Common.Services;

using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Desktop.Common.Storage;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

public sealed class ConversationMuteStateService : IConversationMuteStateService
{
    private const string AlwaysSentinel = "ALWAYS";

    private readonly IDesktopSettingsRepository _settings;
    private readonly ILogger<ConversationMuteStateService> _logger;

    public ConversationMuteStateService(
        IDesktopSettingsRepository settings,
        ILogger<ConversationMuteStateService> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<ConversationMuteState> GetMuteStateAsync(
        PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default)
    {
        var raw = await _settings.GetAppSettingAsync(KeyFor(ownerId, channelId), ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(raw))
        {
            return ConversationMuteState.Off.Instance;
        }

        if (string.Equals(raw, AlwaysSentinel, StringComparison.Ordinal))
        {
            return ConversationMuteState.Always.Instance;
        }

        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var until))
        {
            // Back-compat: pre-typed writers persisted Always as DateTimeOffset.MaxValue.
            return until == DateTimeOffset.MaxValue
                ? ConversationMuteState.Always.Instance
                : new ConversationMuteState.MutedUntil(until);
        }

        _logger.LogWarning(
            "Corrupt mute-state value for owner {OwnerId} channel {ChannelId} — treating as unmuted",
            ownerId.Value, channelId.Value);
        return ConversationMuteState.Off.Instance;
    }

    public async Task<bool> IsMutedAsync(
        PublicIdentityId ownerId, ChannelId channelId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var state = await GetMuteStateAsync(ownerId, channelId, ct).ConfigureAwait(false);
        return state.IsMutedAt(nowUtc);
    }

    public Task SetMuteAsync(
        PublicIdentityId ownerId, ChannelId channelId, MuteDurationPreset preset, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var value = preset switch
        {
            MuteDurationPreset.Off => string.Empty,
            MuteDurationPreset.Always => AlwaysSentinel,
            MuteDurationPreset.OneHour => (nowUtc + TimeSpan.FromHours(1)).ToString("O", CultureInfo.InvariantCulture),
            MuteDurationPreset.EightHours => (nowUtc + TimeSpan.FromHours(8)).ToString("O", CultureInfo.InvariantCulture),
            MuteDurationPreset.OneDay => (nowUtc + TimeSpan.FromDays(1)).ToString("O", CultureInfo.InvariantCulture),
            MuteDurationPreset.SevenDays => (nowUtc + TimeSpan.FromDays(7)).ToString("O", CultureInfo.InvariantCulture),
            _ => string.Empty
        };

        return _settings.SetAppSettingAsync(KeyFor(ownerId, channelId), value, ct);
    }

    private static string KeyFor(PublicIdentityId ownerId, ChannelId channelId) =>
        $"Chat.Mute.{ownerId.Value:N}.{channelId.Value:N}";
}
