// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Desktop.Common.Storage;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using R3;

public sealed class ConversationPinStateService : IConversationPinStateService
{
    private const string PinnedValue = "1";

    private readonly IDesktopSettingsRepository _settings;
    private readonly Subject<ConversationPinChanged> _pinChanged = new();

    public ConversationPinStateService(IDesktopSettingsRepository settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public Observable<ConversationPinChanged> ConversationPinChanged => _pinChanged;

    public async Task<bool> IsPinnedAsync(
        PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default)
    {
        var raw = await _settings.GetAppSettingAsync(KeyFor(ownerId, channelId), ct).ConfigureAwait(false);
        return string.Equals(raw, PinnedValue, StringComparison.Ordinal);
    }

    public async Task SetPinnedAsync(
        PublicIdentityId ownerId, ChannelId channelId, bool isPinned, CancellationToken ct = default)
    {
        await _settings.SetAppSettingAsync(KeyFor(ownerId, channelId), isPinned ? PinnedValue : string.Empty, ct).ConfigureAwait(false);
        _pinChanged.OnNext(new ConversationPinChanged(ownerId, channelId, isPinned));
    }

    private static string KeyFor(PublicIdentityId ownerId, ChannelId channelId) =>
        $"Chat.Pin.{ownerId.Value:N}.{channelId.Value:N}";
}
