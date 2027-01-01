// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Desktop.Common.Storage;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using R3;

public sealed class ConversationPinStateService : IConversationPinStateService
{
    private readonly IDesktopSettingsRepository _settings;
    private readonly ILogger<ConversationPinStateService> _logger;
    private readonly Subject<ConversationPinChanged> _pinChanged = new();

    public ConversationPinStateService(
        IDesktopSettingsRepository settings,
        ILogger<ConversationPinStateService> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Observable<ConversationPinChanged> ConversationPinChanged => _pinChanged;

    public async Task<bool> IsPinnedAsync(
        PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default)
    {
        var pinned = await GetPinnedChannelsAsync(ownerId, ct).ConfigureAwait(false);
        return pinned.Contains(channelId);
    }

    public async Task<IReadOnlySet<ChannelId>> GetPinnedChannelsAsync(
        PublicIdentityId ownerId, CancellationToken ct = default)
    {
        var raw = await _settings.GetAppSettingAsync(KeyFor(ownerId), ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new HashSet<ChannelId>();
        }

        try
        {
            var ids = JsonSerializer.Deserialize<Guid[]>(raw);
            return ids?.Select(id => new ChannelId(id)).ToHashSet() ?? new HashSet<ChannelId>();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Ignoring corrupt {Key} value; no pinned conversations restored.", KeyFor(ownerId));
            return new HashSet<ChannelId>();
        }
    }

    public async Task SetPinnedAsync(
        PublicIdentityId ownerId, ChannelId channelId, bool isPinned, CancellationToken ct = default)
    {
        var pinned = await GetPinnedChannelsAsync(ownerId, ct).ConfigureAwait(false);
        var updated = isPinned
            ? pinned.Concat([channelId]).ToHashSet()
            : pinned.Where(id => id != channelId).ToHashSet();
        await _settings
            .SetAppSettingAsync(
                KeyFor(ownerId),
                JsonSerializer.Serialize(updated.Select(id => id.Value).ToArray()),
                ct)
            .ConfigureAwait(false);
        _pinChanged.OnNext(new ConversationPinChanged(ownerId, channelId, isPinned));
    }

    private static string KeyFor(PublicIdentityId ownerId) => $"Chat.Pins.{ownerId.Value:N}";
}
