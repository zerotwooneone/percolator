// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.ViewModels;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Application.Connections.Events;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Desktop.Common;

using Percolator.Desktop.Common.Collections;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Threading;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using R3;

/// <summary>
/// Primary conversation ViewModel governing active chat transcripts, real-time message ingress,
/// volatile draft persistence, and disappearing message expiration countdowns ([DESK-07], [VM-001]).
/// </summary>
public sealed partial class ChatViewModel : ViewModelBase
{
    private readonly ChannelId _channelId;
    private readonly IChatService _chatService;
    private readonly IChatMessageQueryService _queryService;
    private readonly IConversationStateService _conversationStateService;
    private readonly IChatDraftStateService _draftStateService;
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ChatViewModel> _logger;
    private readonly IFileTransferActionHandler _fileTransferActionHandler;
    private readonly IFileTransferQueryService _fileTransferQueryService;
    private readonly IDialogService _dialogService;
    private readonly IFilePickerService _filePickerService;
    private readonly IIntroductionQueryService _introductionQueryService;
    private readonly IPeerProfileActionService _peerProfileActions;
    private readonly IPersonaAvatarCache _avatarCache;
    private readonly IShellNavigationStateService _navigationService;
    private readonly IPeerContactQueryService _peerContactQuery;
    private readonly IToastService _toastService;
    private readonly IRelayStateService _relayStateService;
    private PublicIdentityId? _remotePeerId;

    /// <summary>
    /// Volatile session memory of user-declined untrusted avatar endpoints keyed on
    /// (owner, peer, endpointUri) — resets on restart [HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK].
    /// </summary>
    private static readonly ConcurrentDictionary<(PublicIdentityId Owner, PublicIdentityId Peer, Uri EndpointUri), byte> DeclinedUntrustedAvatars = new();

    private bool _untrustedAvatarConsentEvaluated;

    private readonly ObservableList<ChatMessageViewModel> _messagesList = new();
    private readonly Dictionary<PayloadId, ChatMessageModel> _modelsById = new();
    private readonly ChatReloadCoordinator _reloadCoordinator;
    private readonly object _lock = new();

    private readonly ObservableList<FileTransferItemViewModel> _transfersList = new();
    private readonly object _transfersLock = new();

    public ChannelId ChannelId => _channelId;

    [ObservableProperty]
    private string _conversationTitle = "Conversation";

    [ObservableProperty]
    private ConversationRouteType _routeType = ConversationRouteType.Relayed;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendMessageCommand))]
    private bool _isPendingOutbound;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendMessageCommand))]
    private string _composerText = string.Empty;

    [ObservableProperty]
    private int _cursorPosition;

    [ObservableProperty]
    private int? _expireAfterSeconds;

    [ObservableProperty]
    private bool _isExpiringMessagesEnabled;

    [ObservableProperty]
    private string _expiringTimerLabel = "4 weeks";

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _hasActiveTransfers;

    [ObservableProperty]
    private bool _is1To1Conversation;

    /// <summary>DESK-12: peer key rotated and needs review — drives the amber banner.</summary>
    [ObservableProperty]
    private bool _safetyNumberNeedsApproval;

    [ObservableProperty]
    private bool _isIntroduceFlyoutOpen;

    [ObservableProperty]
    private ConversationSummaryModel? _selectedCandidateForIntro;

    [ObservableProperty]
    private string _introNoteText = string.Empty;

    [ObservableProperty]
    private bool _hasPendingIntroduction;

    [ObservableProperty]
    private string _pendingIntroductionText = string.Empty;

    [ObservableProperty]
    private IntroductionConsentId? _pendingIntroductionRequestId;

    public INotifyCollectionChangedSynchronizedViewList<ChatMessageViewModel> Messages { get; }
    public INotifyCollectionChangedSynchronizedViewList<FileTransferItemViewModel> Transfers { get; }
    public ObservableList<ConversationSummaryModel> AvailableCandidatesForIntro { get; } = new();

    public ObservableList<string> ComposerAttachments { get; } = new();

    public bool CanSendMessage => !IsPendingOutbound &&
        (!string.IsNullOrWhiteSpace(ComposerText) || ComposerAttachments.Count > 0);

    public ChatViewModel(
        ChannelId channelId,
        IChatService chatService,
        IChatMessageQueryService queryService,
        IConversationStateService conversationStateService,
        IChatDraftStateService draftStateService,
        ICurrentPersonaService currentPersonaService,
        TimeProvider timeProvider,
        ILogger<ChatViewModel> logger,
        ILogger<ChatReloadCoordinator> reloadCoordinatorLogger,
        IFileTransferActionHandler fileTransferActionHandler,
        IFileTransferQueryService fileTransferQueryService,
        IDialogService dialogService,
        IFilePickerService filePickerService,
        IIntroductionQueryService introductionQueryService,
        IPeerProfileActionService peerProfileActions,
        IPersonaAvatarCache avatarCache,
        IShellNavigationStateService navigationService,
        IPeerContactQueryService peerContactQuery,
        IToastService toastService,
        IRelayStateService relayStateService,
        IEventSubscriber eventSubscriber)
    {
        _channelId = channelId;
        _chatService = chatService ?? throw new ArgumentNullException(nameof(chatService));
        _queryService = queryService ?? throw new ArgumentNullException(nameof(queryService));
        _conversationStateService = conversationStateService ?? throw new ArgumentNullException(nameof(conversationStateService));
        _draftStateService = draftStateService ?? throw new ArgumentNullException(nameof(draftStateService));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(reloadCoordinatorLogger);

        _fileTransferActionHandler = fileTransferActionHandler ?? throw new ArgumentNullException(nameof(fileTransferActionHandler));
        _fileTransferQueryService = fileTransferQueryService ?? throw new ArgumentNullException(nameof(fileTransferQueryService));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _filePickerService = filePickerService ?? throw new ArgumentNullException(nameof(filePickerService));
        _introductionQueryService = introductionQueryService ?? throw new ArgumentNullException(nameof(introductionQueryService));
        _peerProfileActions = peerProfileActions ?? throw new ArgumentNullException(nameof(peerProfileActions));
        _avatarCache = avatarCache ?? throw new ArgumentNullException(nameof(avatarCache));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _peerContactQuery = peerContactQuery ?? throw new ArgumentNullException(nameof(peerContactQuery));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _relayStateService = relayStateService ?? throw new ArgumentNullException(nameof(relayStateService));
        ArgumentNullException.ThrowIfNull(eventSubscriber);

        var view = _messagesList.CreateView(x => x);
        Messages = SynchronizationContext.Current != null
            ? view.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : view.ToNotifyCollectionChanged();
        Messages.AddTo(ref Bag);

        var transfersView = _transfersList.CreateView(x => x);
        Transfers = SynchronizationContext.Current != null
            ? transfersView.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : transfersView.ToNotifyCollectionChanged();
        Transfers.AddTo(ref Bag);

        _reloadCoordinator = new ChatReloadCoordinator(_channelId, _queryService, _timeProvider, reloadCoordinatorLogger);
        _reloadCoordinator.AddTo(ref Bag);

        _reloadCoordinator.MessagesLoaded
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(OnMessagesLoaded)
            .AddTo(ref Bag);

        // Track pending connection and title from ConversationStateService
        _conversationStateService.Conversations.ObserveChanged()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => UpdateConversationMetadata())
            .AddTo(ref Bag);

        // Vault lock / persona switch listener: teardown active transfers
        _currentPersonaService.CurrentPersonaChanged
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(p =>
            {
                if (p == null || !p.IdentityId.IsValid)
                {
                    TeardownTransfersOnLock();
                }
            })
            .AddTo(ref Bag);

        // DESK-12: key rotation / verification events refresh the amber banner live.
        eventSubscriber.ObserveEvent<PeerIdentityKeyChangedEvent>()
            .SubscribeAwait(async (evt, ct) =>
            {
                if (_remotePeerId == evt.PeerId)
                {
                    await RefreshSafetyNumberStateAsync(ct).ConfigureAwait(true);
                }
            }, AwaitOperation.Sequential)
            .AddTo(ref Bag);
        eventSubscriber.ObserveEvent<PeerVerificationChangedEvent>()
            .SubscribeAwait(async (evt, ct) =>
            {
                if (_remotePeerId == evt.PeerId)
                {
                    await RefreshSafetyNumberStateAsync(ct).ConfigureAwait(true);
                }
            }, AwaitOperation.Sequential)
            .AddTo(ref Bag);

        UpdateConversationMetadata();
        RestoreVolatileDraft();

        // Expiring message countdown timer & transfer polling: ticks every 1 second
        Observable.Interval(TimeSpan.FromSeconds(1), _timeProvider)
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => OnPeriodicTimerTick())
            .AddTo(ref Bag);

        // Initial message and transfer load
        _ = LoadInitialMessagesAsync();
        _ = RefreshTransfersAndPendingIntroductionsAsync();
    }

    private void OnPeriodicTimerTick()
    {
        TickExpirations();
        if (HasActiveTransfers)
        {
            _ = RefreshTransfersAsync();
        }
    }

    /// <summary>Re-runs the paginated message query (e.g., after channel history was cleared).</summary>
    public void TriggerMessageReload() => _reloadCoordinator.TriggerReload();

    private async Task LoadInitialMessagesAsync()
    {
        IsLoading = true;
        try
        {
            var msgs = await _reloadCoordinator.ReloadImmediateAsync().ConfigureAwait(true);
            OnMessagesLoaded(msgs);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load initial messages for channel {ChannelId}", _channelId);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void OnMessagesLoaded(IReadOnlyList<ChatMessageReadModel> readModels)
    {
        _ = RefreshTransfersAndPendingIntroductionsAsync();

        var currentPersona = _currentPersonaService.CurrentPersona;
        var myId = currentPersona?.IdentityId ?? default;
        var nowUtc = _timeProvider.GetUtcNow();
        var incomingAuthorIds = new HashSet<PublicIdentityId>();

        lock (_lock)
        {
            // Evict rows whose message no longer exists in the reloaded snapshot (e.g. after
            // ChannelHistoryClearedEvent) — an empty snapshot clears everything. When backward
            // pagination lands, older pages must merge here rather than evict.
            var loadedIds = new HashSet<PayloadId>(readModels.Select(r => r.Id));
            for (var i = _messagesList.Count - 1; i >= 0; i--)
            {
                if (!loadedIds.Contains(_messagesList[i].Id))
                {
                    _messagesList[i].Dispose();
                    _messagesList.RemoveAt(i);
                }
            }
            foreach (var staleId in _modelsById.Keys.Where(id => !loadedIds.Contains(id)).ToList())
            {
                _modelsById.Remove(staleId);
            }

            foreach (var readModel in readModels)
            {
                var isOutgoing = myId.IsValid && readModel.AuthorId == myId;
                var timestampUtc = DateTimeOffset.FromUnixTimeMilliseconds((long)readModel.TimestampUnixMs);

                var deliveryStatus = MessageDeliveryStatus.Sent;
                if (readModel.ReadAtUnixMs.HasValue) deliveryStatus = MessageDeliveryStatus.Read;
                else if (readModel.DeliveredAtUnixMs.HasValue) deliveryStatus = MessageDeliveryStatus.Delivered;

                var reactions = readModel.Reactions.Select(r =>
                {
                    var emojiRes = Emoji.Create(r.Emoji);
                    var emojiVal = emojiRes.IsSuccess ? emojiRes.Value : default;
                    return new ReactionGroupModel(
                        emojiVal,
                        r.Count,
                        r.HasReactedByCurrentUser || (myId.IsValid && r.Reactors.Contains(myId)));
                }).ToList();

                var attachmentNames = readModel.Attachments
                    .Select(a => a.FileName ?? string.Empty)
                    .ToList();

                DateTimeOffset? expiresAtUtc = readModel.ExpiresAtUnixMs.HasValue
                    ? DateTimeOffset.FromUnixTimeMilliseconds((long)readModel.ExpiresAtUnixMs.Value)
                    : null;

                if (_modelsById.TryGetValue(readModel.Id, out var existing))
                {
                    existing.Content = readModel.Content;
                    existing.IsTombstone = readModel.IsTombstone;
                    existing.DeliveryStatus = deliveryStatus;
                    existing.Reactions = reactions;
                    existing.AttachmentFileNames = attachmentNames;
                    if (expiresAtUtc.HasValue)
                    {
                        existing.ExpiresAtUtc = expiresAtUtc;
                    }
                    existing.UpdateExpiration(nowUtc);
                }
                else
                {
                    var model = new ChatMessageModel(
                        readModel.Id,
                        _channelId,
                        readModel.AuthorId,
                        isOutgoing ? "You" : $"Peer {readModel.AuthorId.Value:N}"[..12],
                        readModel.Content,
                        timestampUtc,
                        isOutgoing,
                        deliveryStatus,
                        readModel.IsTombstone,
                        expiresAtUtc,
                        reactions,
                        attachmentNames);

                    model.UpdateExpiration(nowUtc);
                    _modelsById[readModel.Id] = model;
                    if (!isOutgoing)
                    {
                        incomingAuthorIds.Add(readModel.AuthorId);
                    }

                    var vm = new ChatMessageViewModel(
                        model,
                        onAddReaction: (msgVm, emoji) => HandleAddReactionAsync(msgVm, emoji),
                        onDeleteMessage: msgVm => HandleDeleteMessageAsync(msgVm));

                    _messagesList.Add(vm);
                }
            }

            RecomputeAuthorHeaders();
        }

        if (incomingAuthorIds.Count > 0 && myId.IsValid)
        {
            _ = EnrichAuthorProfilesAsync(myId, incomingAuthorIds);
        }
    }

    /// <summary>
    /// Recomputes the 5-minute sender-group headers in a single pass. Runs after every
    /// reload because in-place tombstoning/eviction can force a later message to grow a header.
    /// Callers must hold <see cref="_lock"/>.
    /// </summary>
    private void RecomputeAuthorHeaders()
    {
        for (var i = 0; i < _messagesList.Count; i++)
        {
            var model = _messagesList[i].Model;
            var showHeader = true;
            if (i > 0)
            {
                var prev = _messagesList[i - 1].Model;
                showHeader = !(prev.AuthorId == model.AuthorId
                    && prev.IsOutgoing == model.IsOutgoing
                    && model.TimestampUtc - prev.TimestampUtc <= TimeSpan.FromMinutes(5)
                    && !prev.IsTombstone
                    && !prev.IsExpired);
            }

            model.ShowAuthorHeader = showHeader;
        }
    }

    /// <summary>
    /// Overlays published peer profile display names and avatar PNGs onto incoming message
    /// models; null avatars keep identicon rendering ([UISS-002]).
    /// </summary>
    private async Task EnrichAuthorProfilesAsync(PublicIdentityId ownerId, IReadOnlyCollection<PublicIdentityId> authorIds)
    {
        try
        {
            var profiles = await _peerProfileActions.GetProfilesAsync(ownerId, authorIds).ConfigureAwait(true);

            foreach (var authorId in authorIds)
            {
                var avatar = await _avatarCache.GetPeerAvatarAsync(ownerId, authorId).ConfigureAwait(true);
                profiles.TryGetValue(authorId, out var profile);

                lock (_lock)
                {
                    foreach (var model in _modelsById.Values.Where(m => m.AuthorId == authorId && !m.IsOutgoing))
                    {
                        if (!string.IsNullOrWhiteSpace(profile?.DisplayName))
                        {
                            model.AuthorDisplayName = profile!.DisplayName;
                        }

                        if (avatar is not null)
                        {
                            model.AvatarBytes = avatar;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to enrich author profiles for channel {ChannelId}", _channelId);
        }
    }

    private void UpdateConversationMetadata()
    {
        var match = _conversationStateService.Conversations.FirstOrDefault(c => c.ConversationId == _channelId);
        if (match != null)
        {
            ConversationTitle = match.DisplayName;
            RouteType = match.RouteType;
            IsPendingOutbound = match.IsPendingOutbound;
            Is1To1Conversation = match.Kind == ConversationChannelKind.Direct;
            _remotePeerId = Is1To1Conversation ? match.PeerOrGroupId : null;
            _ = RefreshSafetyNumberStateAsync(CancellationToken.None);

            // [HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK]: prompt once per chat-open for avatars
            // hosted on relays this persona is not linked to.
            if (Is1To1Conversation && !_untrustedAvatarConsentEvaluated)
            {
                _untrustedAvatarConsentEvaluated = true;
                _ = EvaluateUntrustedAvatarConsentAsync(match.PeerOrGroupId);
            }
        }

        // Update available candidate contacts for introduction
        var candidates = _conversationStateService.Conversations
            .Where(conv => conv.ConversationId != _channelId &&
                conv.PeerOrGroupId.IsValid &&
                (match == null || conv.PeerOrGroupId != match.PeerOrGroupId))
            .ToList();
        ObservableListDiff.SyncInPlace(
            AvailableCandidatesForIntro,
            candidates,
            c => (c.Kind, c.ConversationId, c.PeerOrGroupId, c.RelayId));
        if (SelectedCandidateForIntro == null && AvailableCandidatesForIntro.Count > 0)
        {
            SelectedCandidateForIntro = AvailableCandidatesForIntro[0];
        }
    }

    /// <summary>
    /// DESK-12: loads the pin-store verification state for the remote peer so the
    /// amber "safety number changed" banner reflects rotation/acknowledgement live.
    /// </summary>
    private async Task RefreshSafetyNumberStateAsync(CancellationToken ct)
    {
        var persona = _currentPersonaService.CurrentPersona;
        var peerId = _remotePeerId;
        if (persona == null || peerId is not { IsValid: true } pid)
        {
            SafetyNumberNeedsApproval = false;
            return;
        }

        try
        {
            var verification = await OffUiThread.RunAsync(
                    t => _peerContactQuery.GetPeerVerificationAsync(persona.IdentityId, pid, t), ct)
                .ConfigureAwait(true);
            SafetyNumberNeedsApproval = verification.NeedsApproval;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to refresh safety-number state for channel {ChannelId}", _channelId);
        }
    }

    /// <summary>Opens the right-anchored inspector drawer on this conversation's target.</summary>
    [RelayCommand]
    private void OpenInspector()
    {
        InspectorTarget target = Is1To1Conversation && _remotePeerId is { } pid
            ? new InspectorTarget(InspectorTargetKind.DirectPeer, pid)
            : new InspectorTarget(InspectorTargetKind.Group, new PublicIdentityId(_channelId.Value));
        _navigationService.OpenInspector(target);
    }

    /// <summary>
    /// [HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK]: if the peer's avatar points at a relay this
    /// persona is not linked to, prompt once for consent before fetching — connecting
    /// discloses the local IP to that relay. "Skip" is remembered in volatile session
    /// memory keyed on (owner, peer, endpoint).
    /// </summary>
    private async Task EvaluateUntrustedAvatarConsentAsync(PublicIdentityId peerId)
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona is null || !persona.IdentityId.IsValid || !peerId.IsValid)
        {
            return;
        }

        try
        {
            var status = await _peerProfileActions
                .CheckUntrustedAvatarStatusAsync(persona.IdentityId, peerId).ConfigureAwait(true);

            if (!status.RequiresConsent || status.UntrustedEndpointUri is null)
            {
                return;
            }

            var endpointUri = status.UntrustedEndpointUri;

            var key = (persona.IdentityId, peerId, endpointUri);
            if (DeclinedUntrustedAvatars.ContainsKey(key))
            {
                return;
            }

            var result = await _dialogService.ShowAsync(new DialogRequest(
                "External Relay Avatar",
                $"Download {ConversationTitle}'s profile picture from unlinked Relay '{endpointUri}'? Connecting discloses your IP address to that Relay.",
                "Download",
                "Skip")).ConfigureAwait(true);

            if (result == DialogResult.Primary)
            {
                var fetchResult = await _peerProfileActions
                    .FetchConsentedUntrustedAvatarAsync(persona.IdentityId, peerId).ConfigureAwait(true);
                if (fetchResult.IsFailure)
                {
                    _logger.LogWarning("Consented untrusted avatar fetch failed for peer {PeerId}: {Error}",
                        peerId, fetchResult.Error.Description);
                }
            }
            else
            {
                DeclinedUntrustedAvatars[key] = 1;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Untrusted avatar consent evaluation failed for peer {PeerId}", peerId);
        }
    }

    private void RestoreVolatileDraft()
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid) return;

        var draft = _draftStateService.GetDraft(currentPersona.IdentityId, _channelId);
        ComposerText = draft.Text;
        CursorPosition = draft.CursorPosition;
        ExpireAfterSeconds = draft.ExpireAfterSeconds;
        UpdateExpirationLabel();

        ComposerAttachments.Clear();
        foreach (var att in draft.Attachments)
        {
            ComposerAttachments.Add(att);
        }

        OnPropertyChanged(nameof(ComposerText));
        OnPropertyChanged(nameof(CursorPosition));
        OnPropertyChanged(nameof(CanSendMessage));
    }

    partial void OnComposerTextChanged(string value)
    {
        SaveVolatileDraft();
    }

    partial void OnExpireAfterSecondsChanged(int? value)
    {
        UpdateExpirationLabel();
        SaveVolatileDraft();
    }

    private void UpdateExpirationLabel()
    {
        IsExpiringMessagesEnabled = ExpireAfterSeconds.HasValue && ExpireAfterSeconds.Value > 0;
        ExpiringTimerLabel = ExpireAfterSeconds switch
        {
            30 => "30s",
            300 => "5m",
            3600 => "1h",
            86400 => "1d",
            604800 => "1w",
            2419200 => "4w",
            _ => "Off"
        };
    }

    private void SaveVolatileDraft()
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid) return;

        var draft = new ChatDraftModel(
            ComposerText,
            CursorPosition,
            ComposerAttachments.ToList(),
            ExpireAfterSeconds);

        _draftStateService.SaveDraft(currentPersona.IdentityId, _channelId, draft);
    }

    [RelayCommand(CanExecute = nameof(CanSendMessage))]
    private async Task SendMessageAsync()
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid)
        {
            _logger.LogWarning("Cannot send message: no active persona");
            return;
        }

        var text = ComposerText.Trim();
        if (string.IsNullOrEmpty(text) && ComposerAttachments.Count == 0) return;

        var conversation = _conversationStateService.Conversations.FirstOrDefault(c => c.ConversationId == _channelId);
        PublicIdentityId? recipientId = conversation is { Kind: ConversationChannelKind.Direct }
            ? conversation.PeerOrGroupId
            : null;

        var route = DeliveryRoute.RelayedOneToOne;

        var command = new SendMessageCommand(
            ChannelId: _channelId,
            AuthorId: currentPersona.IdentityId,
            RecipientIdentityId: recipientId,
            RecipientDeviceId: DeviceId.Primary,
            Route: route,
            Content: text,
            Mentions: null,
            ReplyContext: null,
            LinkPreview: null,
            Attachments: null);

        try
        {
            var result = await OffUiThread.RunAsync(t => _chatService.SendMessageAsync(command, t).AsTask()).ConfigureAwait(true);
            if (result.IsSuccess)
            {
                ComposerText = string.Empty;
                ComposerAttachments.Clear();
                _draftStateService.ClearDraft(currentPersona.IdentityId, _channelId);

                // Optimistically request reload to pick up saved message
                _reloadCoordinator.TriggerReload();

                // The outbox job is durably pending regardless — surface the queue when
                // no relay is reachable so the user isn't surprised by a quiet send.
                if (_relayStateService.Relays.Any()
                    && _relayStateService.Relays.All(r => r.Status != RelayConnectionStatus.Connected))
                {
                    _toastService.Show(
                        "No relay connected — message queued and will send when the connection returns",
                        ToastKind.Warning);
                }
            }
            else
            {
                _logger.LogWarning("Failed to send message: {Error}", result.Error.Description);
                _toastService.Show("Message could not be sent", ToastKind.Error);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error sending message on channel {ChannelId}", _channelId);
            _toastService.Show("Message could not be sent — an unexpected error occurred", ToastKind.Error);
        }
    }

    private async Task HandleAddReactionAsync(ChatMessageViewModel msgVm, Emoji emoji)
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid) return;

        var conversation = _conversationStateService.Conversations.FirstOrDefault(c => c.ConversationId == _channelId);
        var route = DeliveryRoute.RelayedOneToOne;

        var command = new AddReactionCommand(
            TargetPayloadId: msgVm.Id,
            ChannelId: _channelId,
            AuthorId: currentPersona.IdentityId,
            RecipientIdentityId: conversation is { Kind: ConversationChannelKind.Direct } ? conversation.PeerOrGroupId : null,
            RecipientDeviceId: DeviceId.Primary,
            Route: route,
            Emoji: emoji);

        await OffUiThread.RunAsync(t => _chatService.AddReactionAsync(command, t).AsTask()).ConfigureAwait(true);
        _reloadCoordinator.TriggerReload();
    }

    private async Task HandleDeleteMessageAsync(ChatMessageViewModel msgVm)
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid) return;

        var conversation = _conversationStateService.Conversations.FirstOrDefault(c => c.ConversationId == _channelId);
        var route = DeliveryRoute.RelayedOneToOne;

        var command = new DeleteMessageCommand(
            TargetPayloadId: msgVm.Id,
            ChannelId: _channelId,
            RequestedBy: currentPersona.IdentityId,
            RecipientIdentityId: conversation is { Kind: ConversationChannelKind.Direct } ? conversation.PeerOrGroupId : null,
            RecipientDeviceId: DeviceId.Primary,
            Route: route);

        await OffUiThread.RunAsync(t => _chatService.DeleteMessageAsync(command, t).AsTask()).ConfigureAwait(true);
        _reloadCoordinator.TriggerReload();
    }

    [RelayCommand]
    private void CycleDisappearingTimer()
    {
        ExpireAfterSeconds = ExpireAfterSeconds switch
        {
            null => 30,
            30 => 300,
            300 => 3600,
            3600 => 86400,
            86400 => 604800,
            604800 => 2419200,
            _ => null
        };
    }

    [RelayCommand]
    private void RemoveAttachment(string fileName)
    {
        ComposerAttachments.Remove(fileName);
        SaveVolatileDraft();
        OnPropertyChanged(nameof(CanSendMessage));
    }

    private void TickExpirations()
    {
        var nowUtc = _timeProvider.GetUtcNow();
        lock (_lock)
        {
            foreach (var vm in _messagesList)
            {
                vm.Model.UpdateExpiration(nowUtc);
            }
        }
    }

    #region File Transfer Operations

    [RelayCommand]
    public async Task SendFileAsync()
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid)
        {
            _logger.LogWarning("Cannot initiate file transfer: no active persona.");
            return;
        }

        var match = _conversationStateService.Conversations.FirstOrDefault(c => c.ConversationId == _channelId);
        var contactName = match?.DisplayName ?? "Peer";

        // Unavoidable IP-disclosure notice
        var disclosureResult = await _dialogService.ShowAsync(new DialogRequest(
            Title: "Direct P2P File Transfer IP Disclosure",
            Message: $"Direct P2P file transfer connects directly to {contactName} (and group swarm peers) without relaying through the Exchange. This reveals your IP address to participating peers.",
            PrimaryButtonText: "I Understand & Connect Directly",
            CloseButtonText: "Cancel")).ConfigureAwait(true);

        if (disclosureResult != DialogResult.Primary)
        {
            _logger.LogInformation("File transfer cancelled by user at IP disclosure notice.");
            return;
        }

        var selectedFiles = await _filePickerService.PickFilesAsync("Select file(s) to transfer", allowMultiple: true).ConfigureAwait(true);
        if (selectedFiles == null || selectedFiles.Count == 0) return;

        var firstFile = selectedFiles[0];
        var directory = Path.GetDirectoryName(firstFile);
        if (string.IsNullOrEmpty(directory)) return;

        var rootPath = RootDirectoryPath.Parse(directory);
        var relativePaths = selectedFiles
            .Select(f => SanitizedRelativePath.Parse(Path.GetRelativePath(directory, f)))
            .ToList();

        var recipients = match != null && match.PeerOrGroupId.IsValid
            ? new[] { match.PeerOrGroupId }
            : Array.Empty<PublicIdentityId>();

        var bundleName = RootBundleName.Parse(Path.GetFileName(firstFile));

        try
        {
            var result = await _fileTransferActionHandler.InitiateTransferAsync(
                channelId: _channelId,
                localInitiator: currentPersona.IdentityId,
                recipients: recipients,
                sourceRoot: rootPath,
                filePaths: relativePaths,
                wanPolicy: DirectWanPolicy.ExplicitlyAllowed,
                customBundleName: bundleName).ConfigureAwait(true);

            if (result.IsSuccess)
            {
                await RefreshTransfersAsync().ConfigureAwait(true);
            }
            else
            {
                _logger.LogWarning("Failed to initiate transfer: {Error}", result.Error.Description);
                _toastService.Show("File transfer could not be started", ToastKind.Error);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error initiating file transfer on channel {ChannelId}", _channelId);
            _toastService.Show("File transfer could not be started — an unexpected error occurred", ToastKind.Error);
        }
    }

    public async Task AcceptTransferAsync(TransferSessionId sessionId)
    {
        var match = _conversationStateService.Conversations.FirstOrDefault(c => c.ConversationId == _channelId);
        var contactName = match?.DisplayName ?? "Peer";

        // Unavoidable IP-disclosure notice
        var disclosureResult = await _dialogService.ShowAsync(new DialogRequest(
            Title: "Direct P2P File Transfer IP Disclosure",
            Message: $"Direct P2P file transfer connects directly to {contactName} (and group swarm peers) without relaying through the Exchange. This reveals your IP address to participating peers.",
            PrimaryButtonText: "I Understand & Connect Directly",
            CloseButtonText: "Cancel")).ConfigureAwait(true);

        if (disclosureResult != DialogResult.Primary)
        {
            _logger.LogInformation("Transfer acceptance cancelled at IP disclosure notice.");
            return;
        }

        var destinationFolder = await _filePickerService.PickFolderAsync("Select Destination Folder").ConfigureAwait(true);
        if (string.IsNullOrEmpty(destinationFolder)) return;

        try
        {
            var result = await _fileTransferActionHandler.AcceptTransferAsync(
                sessionId,
                RootDirectoryPath.Parse(destinationFolder)).ConfigureAwait(true);

            if (result.IsSuccess)
            {
                await RefreshTransfersAsync().ConfigureAwait(true);
            }
            else
            {
                _logger.LogWarning("Failed to accept transfer: {Error}", result.Error.Description);
                _toastService.Show("File transfer could not be accepted", ToastKind.Error);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error accepting file transfer {SessionId}", sessionId);
            _toastService.Show("File transfer could not be accepted — an unexpected error occurred", ToastKind.Error);
        }
    }

    public async Task PauseTransferAsync(TransferSessionId sessionId)
    {
        await _fileTransferActionHandler.PauseTransferAsync(sessionId).ConfigureAwait(true);
        await RefreshTransfersAsync().ConfigureAwait(true);
    }

    public async Task ResumeTransferAsync(TransferSessionId sessionId)
    {
        await _fileTransferActionHandler.ResumeTransferAsync(sessionId).ConfigureAwait(true);
        await RefreshTransfersAsync().ConfigureAwait(true);
    }

    public async Task StopSeedingAsync(TransferSessionId sessionId)
    {
        await _fileTransferActionHandler.StopSeedingAsync(sessionId).ConfigureAwait(true);
        await RefreshTransfersAsync().ConfigureAwait(true);
    }

    public async Task CancelTransferAsync(TransferSessionId sessionId)
    {
        await _fileTransferActionHandler.CancelTransferAsync(sessionId, TransferTerminationReason.SenderCancelled).ConfigureAwait(true);
        await RefreshTransfersAsync().ConfigureAwait(true);
    }

    public async Task RefreshTransfersAndPendingIntroductionsAsync()
    {
        await RefreshTransfersAsync().ConfigureAwait(true);
        await RefreshPendingIntroductionsAsync().ConfigureAwait(true);
    }

    public async Task RefreshTransfersAsync()
    {
        try
        {
            var match = _conversationStateService.Conversations.FirstOrDefault(c => c.ConversationId == _channelId);
            var recipientId = match?.PeerOrGroupId;

            var all = await _fileTransferQueryService.GetAllTransfersAsync().ConfigureAwait(true);
            var relevant = all.Where(t =>
                (t.ChannelId.HasValue && t.ChannelId.Value == _channelId) ||
                (!t.ChannelId.HasValue && recipientId.HasValue && recipientId.Value.IsValid && t.InitiatorId == recipientId.Value)).ToList();

            lock (_transfersLock)
            {
                var existingById = _transfersList.ToDictionary(t => t.SessionId);
                var activeIds = new HashSet<TransferSessionId>();

                foreach (var model in relevant)
                {
                    activeIds.Add(model.SessionId);
                    if (existingById.TryGetValue(model.SessionId, out var existingItem))
                    {
                        existingItem.UpdateState(
                            model.DownloadedBytes.Bytes,
                            model.TotalBytes.Bytes,
                            model.Status,
                            model.DownloadSpeed.BytesPerSecond,
                            model.ConnectedPeers.Count,
                            model.ConnectedStreams.Count);
                    }
                    else
                    {
                        var newItem = new FileTransferItemViewModel(
                            model.SessionId,
                            model.RootName.Value,
                            model.TotalBytes.Bytes,
                            model.DownloadedBytes.Bytes,
                            model.Status,
                            model.DownloadSpeed.BytesPerSecond,
                            model.ConnectedPeers.Count,
                            model.ConnectedStreams.Count,
                            onAccept: AcceptTransferAsync,
                            onCancel: CancelTransferAsync,
                            onPause: PauseTransferAsync,
                            onResume: ResumeTransferAsync,
                            onStopSeeding: StopSeedingAsync);

                        _transfersList.Add(newItem);
                    }
                }

                for (int i = _transfersList.Count - 1; i >= 0; i--)
                {
                    if (!activeIds.Contains(_transfersList[i].SessionId))
                    {
                        _transfersList[i].Dispose();
                        _transfersList.RemoveAt(i);
                    }
                }

                HasActiveTransfers = _transfersList.Count > 0;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error refreshing file transfers for channel {ChannelId}", _channelId);
        }
    }

    private void TeardownTransfersOnLock()
    {
        lock (_transfersLock)
        {
            foreach (var transfer in _transfersList)
            {
                if (transfer.IsInFlight || transfer.IsSeeding)
                {
                    var sessionId = transfer.SessionId;
                    _fileTransferActionHandler.CancelTransferAsync(sessionId, TransferTerminationReason.SenderCancelled)
                        .AsTask()
                        .ContinueWith(t =>
                        {
                            if (t.IsFaulted && t.Exception != null)
                            {
                                _logger.LogError(t.Exception, "Failed to cancel transfer {SessionId} on vault lock teardown.", sessionId);
                            }
                        }, TaskScheduler.Default);
                }
            }
        }
    }

    #endregion

    #region Introduction Operations

    [RelayCommand]
    public async Task RequestIntroductionConsentAsync()
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid || SelectedCandidateForIntro == null) return;

        var cmd = new RequestIntroductionConsentCommand(
            ChannelId: _channelId,
            RequesterId: currentPersona.IdentityId,
            CandidatePeerId: SelectedCandidateForIntro.PeerOrGroupId,
            CandidateDisplayName: SelectedCandidateForIntro.DisplayName,
            ForwardChannelId: SelectedCandidateForIntro.ConversationId,
            Note: string.IsNullOrWhiteSpace(IntroNoteText) ? null : IntroNoteText.Trim());

        var result = await OffUiThread.RunAsync(t => _chatService.RequestIntroductionConsentAsync(cmd, t).AsTask()).ConfigureAwait(true);
        if (result.IsSuccess)
        {
            IntroNoteText = string.Empty;
            IsIntroduceFlyoutOpen = false;
        }
        else
        {
            _logger.LogWarning("Failed to request introduction consent: {Error}", result.Error.Description);
        }
    }

    [RelayCommand]
    public async Task AllowPendingIntroductionAsync()
    {
        if (PendingIntroductionRequestId is not { IsValid: true } allowRequestId) return;

        var cmd = new RespondToIntroductionConsentCommand(allowRequestId, Allowed: true);
        var result = await OffUiThread.RunAsync(t => _chatService.RespondToIntroductionConsentAsync(cmd, t).AsTask()).ConfigureAwait(true);
        if (result.IsSuccess)
        {
            HasPendingIntroduction = false;
            PendingIntroductionRequestId = null;
            PendingIntroductionText = string.Empty;
        }
    }

    [RelayCommand]
    public async Task DeclinePendingIntroductionAsync()
    {
        if (PendingIntroductionRequestId is not { IsValid: true } declineRequestId) return;

        var cmd = new RespondToIntroductionConsentCommand(declineRequestId, Allowed: false, DeclineReason: "Declined by user.");
        var result = await OffUiThread.RunAsync(t => _chatService.RespondToIntroductionConsentAsync(cmd, t).AsTask()).ConfigureAwait(true);
        if (result.IsSuccess)
        {
            HasPendingIntroduction = false;
            PendingIntroductionRequestId = null;
            PendingIntroductionText = string.Empty;
        }
    }

    public async Task RefreshPendingIntroductionsAsync()
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid) return;

        try
        {
            var match = _conversationStateService.Conversations.FirstOrDefault(c => c.ConversationId == _channelId);
            var recipientId = match?.PeerOrGroupId;

            var pending = await _introductionQueryService.GetPendingInboundRequestsAsync(currentPersona.IdentityId).ConfigureAwait(true);
            var matching = pending.FirstOrDefault(p =>
                p.ChannelId == _channelId ||
                (recipientId.HasValue && recipientId.Value.IsValid && p.RemotePeerId == recipientId.Value));

            if (matching != null)
            {
                HasPendingIntroduction = true;
                PendingIntroductionRequestId = matching.RequestId;
                var noteSuffix = string.IsNullOrWhiteSpace(matching.Note) ? "" : $" Note: \"{matching.Note}\"";
                PendingIntroductionText = $"🤝 {ConversationTitle} wants to introduce {matching.CandidateDisplayName} to you.{noteSuffix}";
            }
            else
            {
                HasPendingIntroduction = false;
                PendingIntroductionRequestId = null;
                PendingIntroductionText = string.Empty;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error refreshing pending introductions for channel {ChannelId}", _channelId);
        }
    }

    #endregion

    protected override void DisposeCore()
    {
        SaveVolatileDraft();
        TeardownTransfersOnLock();

        lock (_lock)
        {
            foreach (var vm in _messagesList)
            {
                vm.Dispose();
            }
            _messagesList.Clear();
            _modelsById.Clear();
        }

        lock (_transfersLock)
        {
            foreach (var t in _transfersList)
            {
                t.Dispose();
            }
            _transfersList.Clear();
        }

        base.DisposeCore();
    }
}
