// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Services;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Common.Navigation;
using Percolator.PluginSdk.Events;

/// <summary>
/// Mute-aware notification fanout ([DESK-14]): each appended payload event is gated on the
/// strict inbound-silence invariant — quarantined requests, pending group invites, own
/// outbound echoes, muted conversations, and the focused/selected conversation never
/// surface a notification.
/// </summary>
public sealed class DesktopNotificationCoordinator : IHostedService
{
    private readonly IEventSubscriber _eventSubscriber;
    private readonly IConversationListQueryService _conversationQueryService;
    private readonly IConversationMuteStateService _muteStateService;
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly IShellNavigationStateService _navigationService;
    private readonly IPlatformNotificationBridge _notificationBridge;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DesktopNotificationCoordinator> _logger;

    private IDisposable? _subscription;

    public DesktopNotificationCoordinator(
        IEventSubscriber eventSubscriber,
        IConversationListQueryService conversationQueryService,
        IConversationMuteStateService muteStateService,
        ICurrentPersonaService currentPersonaService,
        IShellNavigationStateService navigationService,
        IPlatformNotificationBridge notificationBridge,
        TimeProvider timeProvider,
        ILogger<DesktopNotificationCoordinator> logger)
    {
        _eventSubscriber = eventSubscriber ?? throw new ArgumentNullException(nameof(eventSubscriber));
        _conversationQueryService = conversationQueryService ?? throw new ArgumentNullException(nameof(conversationQueryService));
        _muteStateService = muteStateService ?? throw new ArgumentNullException(nameof(muteStateService));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _notificationBridge = notificationBridge ?? throw new ArgumentNullException(nameof(notificationBridge));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = _eventSubscriber.Subscribe<ChannelPayloadAppendedEvent>(OnPayloadAppendedAsync);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }

    private async ValueTask OnPayloadAppendedAsync(ChannelPayloadAppendedEvent evt, CancellationToken ct)
    {
        try
        {
            // Publish sites that carry no routing context (e.g. facade relays) leave the
            // owner unset — nothing to notify on.
            if (!evt.OwnerIdentityId.IsValid || evt.SenderIdentityId == evt.OwnerIdentityId)
            {
                return;
            }

            var nowUtc = _timeProvider.GetUtcNow();
            var nowMs = (ulong)nowUtc.ToUnixTimeMilliseconds();
            var conversations = await _conversationQueryService
                .GetConversationsAsync(evt.OwnerIdentityId, nowMs, ct)
                .ConfigureAwait(false);
            var conversation = conversations.FirstOrDefault(c => c.ChannelId == evt.ChannelId);

            // Strict inbound silence: quarantined 1:1 requests and pending Group V2 invites
            // never produce a notification.
            if (conversation is null || conversation.IsPendingAcceptance)
            {
                return;
            }

            if (await _muteStateService
                    .IsMutedAsync(evt.OwnerIdentityId, evt.ChannelId, nowUtc, ct)
                    .ConfigureAwait(false))
            {
                return;
            }

            if (evt.OwnerIdentityId == _currentPersonaService.CurrentPersona?.IdentityId
                && _navigationService.SelectedConversationId.CurrentValue == evt.ChannelId
                && IsMainWindowFocused())
            {
                return;
            }

            await _notificationBridge
                .ShowMessageNotificationAsync(
                    conversation.Title,
                    "New encrypted message",
                    evt.OwnerIdentityId,
                    conversation.RelayIdentityId ?? default,
                    evt.ChannelId,
                    ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Notification dispatch failed for channel {ChannelId}", evt.ChannelId);
        }
    }

    private static bool IsMainWindowFocused() =>
        (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)
            ?.MainWindow?.IsActive == true;
}
