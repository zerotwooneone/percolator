namespace Percolator.Desktop.Common.Services;

using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Desktop.Common.Storage;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;

public sealed class ConversationMuteStateService : IConversationMuteStateService
{
    private readonly IDesktopSettingsRepository _settings;

    public ConversationMuteStateService(IDesktopSettingsRepository settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public async Task<DateTimeOffset?> GetMutedUntilAsync(
        PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default)
    {
        var raw = await _settings.GetAppSettingAsync(KeyFor(ownerId, channelId), ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var until)
            ? until
            : null;
    }

    public async Task<bool> IsMutedAsync(
        PublicIdentityId ownerId, ChannelId channelId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var until = await GetMutedUntilAsync(ownerId, channelId, ct).ConfigureAwait(false);
        return until.HasValue && until.Value > nowUtc;
    }

    public Task SetMuteAsync(
        PublicIdentityId ownerId, ChannelId channelId, MuteDurationPreset preset, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var value = preset switch
        {
            MuteDurationPreset.Off => string.Empty,
            MuteDurationPreset.Always => DateTimeOffset.MaxValue.ToString("O", CultureInfo.InvariantCulture),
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
