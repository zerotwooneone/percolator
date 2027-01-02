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
using Microsoft.Extensions.Logging;
using ObservableCollections;
using Percolator.Application.Connections.Events;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Desktop.Common;

using Percolator.Desktop.Common.Collections;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Threading;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Inspector.Services;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Security;
using R3;

/// <summary>
/// Primary conversation ViewModel governing the active chat transcript ([DESK-07], [VM-001]).
/// Wave 3: composes the Wave-2 surfaces — <see cref="ChatComposerViewModel"/> owns drafting,
/// sending and P2P transfers; this VM owns the heterogeneous transcript rows
/// (<see cref="IChatTranscriptItem"/>), backward pagination, mark-read + receipt policy,
/// and per-message <see cref="ChatMessageActions"/> wiring.
/// </summary>
public sealed partial class ChatViewModel : ViewModelBase
{
    private const int BackwardPageSize = 50;
    private static readonly TimeSpan MarkReadThrottle = TimeSpan.FromSeconds(2);

    private readonly ChannelId _channelId;
    private readonly IChatService _chatService;
    private readonly IChatMessageQueryService _queryService;
    private readonly IConversationStateService _conversationStateService;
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
    private readonly IChatComposerViewModelFactory _composerFactory;
    private readonly Func<EmojiPickerViewModel> _emojiPickerViewModelFactory;
    private readonly IGroupProfileQueryService _groupProfileQuery;
    private readonly IBlobStorageService _blobStorage;
    private readonly IClipboardService _clipboardService;
    private readonly IDesktopSettingsRepository _settingsRepository;
    private readonly IInspectorActionService _inspectorActions;
    private readonly ILauncherService _launcher;
    private readonly ITransferDismissalService _transferDismissal;
    private PublicIdentityId? _remotePeerId;

    /// <summary>
    /// Volatile session memory of user-declined untrusted avatar endpoints keyed on
    /// (owner, peer, endpointUri) — resets on restart [HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK].
    /// </summary>
    private static readonly ConcurrentDictionary<(PublicIdentityId Owner, PublicIdentityId Peer, Uri EndpointUri), byte> DeclinedUntrustedAvatars = new();

    private bool _untrustedAvatarConsentEvaluated;

    private readonly ObservableList<ChatMessageViewModel> _messagesList = new();
    private readonly Dictionary<PayloadId, ChatMessageModel> _modelsById = new();

    /// <summary>Ids covered by the most recent head-snapshot reload; backward-paginated
    /// rows merge below that window and are not evicted by head reloads.</summary>
    private HashSet<PayloadId> _headWindowIds = new();
    private readonly ChatReloadCoordinator _reloadCoordinator;
    private readonly object _lock = new();

    /// <summary>
    /// Serializes async merge entry — attachment cache flags need an off-UI-thread pass
    /// (<see cref="IBlobStorageService.IsCachedLocally"/> is sync-over-async chunk-store
    /// I/O), and consecutive MessagesLoaded emissions must apply in order.
    /// </summary>
    private Task _pendingMerge = Task.CompletedTask;

    private readonly ObservableList<IChatTranscriptItem> _transcriptRows = new();

    /// <summary>Unread count captured at conversation open, before mark-read clears it.</summary>
    private int _initialUnreadCount;
    private bool _unreadCountCaptured;
    private bool _unreadDividerAnchored;
    private PayloadId? _unreadDividerMessageId;

    private bool _sendReadReceipts = true;
    private DateTimeOffset _lastMarkReadRequest = DateTimeOffset.MinValue;

    private readonly ObservableList<FileTransferItemViewModel> _transfersList = new();
    private readonly object _transfersLock = new();

    public ChannelId ChannelId => _channelId;

    /// <summary>Per-channel composer (draft/send/reply/edit/P2P attach) created inside the
    /// channel's DI scope so its scoped dependencies share this conversation's lifetime.</summary>
    public ChatComposerViewModel Composer { get; }

    [ObservableProperty]
    private string _conversationTitle = "Conversation";

    /// <summary>Peer avatar bytes for the header pill (null → identicon fallback).</summary>
    [ObservableProperty]
    private byte[]? _conversationAvatarBytes;

    /// <summary>Identity-key hex backing the header pill's identicon.</summary>
    [ObservableProperty]
    private string _headerIdentityKeyHex = string.Empty;

    [ObservableProperty]
    private bool _isPendingOutbound;

    [ObservableProperty]
    private bool _isExpiringMessagesEnabled;

    [ObservableProperty]
    private string _expiringTimerLabel = "Off";

    [ObservableProperty]
    private bool _isLoading;

    /// <summary>Backward-pagination in flight; drives the transcript header spinner.</summary>
    [ObservableProperty]
    private bool _isLoadingOlder;

    /// <summary>Whether older pages remain on the channel (false once a short page lands).</summary>
    [ObservableProperty]
    private bool _hasOlderMessages = true;

    /// <summary>True when the transcript holds no message rows (empty-state placeholder).</summary>
    [ObservableProperty]
    private bool _isTranscriptEmpty = true;

    /// <summary>Mirrors <see cref="IShellNavigationStateService.IsInspectorOpen"/> for the
    /// header toggle's active state; kept as a VM property so headless tests can assert it.</summary>
    [ObservableProperty]
    private bool _isInspectorOpen;

    [ObservableProperty]
    private bool _hasActiveTransfers;

    /// <summary>Transfer-strip expansion state; the header chevron binds TwoWay.</summary>
    [ObservableProperty]
    private bool _isTransfersExpanded = true;

    /// <summary>Header summary — "N transfers · X/s", "N completed", or "N transfer(s)".</summary>
    [ObservableProperty]
    private string _transfersSummaryText = string.Empty;

    /// <summary>True while any listed transfer is Completed/Failed/Cancelled (dismiss-all affordance).</summary>
    [ObservableProperty]
    private bool _hasDismissibleTransfers;

    /// <summary>Guards the first-load collapse so it runs once per VM instance.</summary>
    private bool _transfersExpansionInitialized;

    [ObservableProperty]
    private bool _is1To1Conversation;

    /// <summary>DESK-12: peer key rotated and needs review — mirrors the composer's urgent gate.</summary>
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

    /// <summary>Flat VM list retained for tests/header grouping; the view binds <see cref="TranscriptItems"/>.</summary>
    public INotifyCollectionChangedSynchronizedViewList<ChatMessageViewModel> Messages { get; }

    /// <summary>Heterogeneous transcript rows (header / date separators / unread divider / messages).</summary>
    public INotifyCollectionChangedSynchronizedViewList<IChatTranscriptItem> TranscriptItems { get; }

    public INotifyCollectionChangedSynchronizedViewList<FileTransferItemViewModel> Transfers { get; }
    public ObservableList<ConversationSummaryModel> AvailableCandidatesForIntro { get; } = new();

    /// <summary>Raised when a reply quote is invoked — the view scrolls the parent row into view.</summary>
    public event Action<PayloadId>? JumpToMessageRequested;

    /// <summary>Picker-factory seam shared with <see cref="ChatComposerViewModel"/> — the transcript
    /// host uses it for the bubble reaction picker (F1/F4).</summary>
    public Func<EmojiPickerViewModel> EmojiPickerViewModelFactory => _emojiPickerViewModelFactory;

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
        IChatComposerViewModelFactory composerFactory,
        Func<EmojiPickerViewModel> emojiPickerViewModelFactory,
        IGroupProfileQueryService groupProfileQuery,
        IBlobStorageService blobStorage,
        IClipboardService clipboardService,
        IDesktopSettingsRepository settingsRepository,
        IInspectorActionService inspectorActions,
        ILauncherService launcherService,
        ITransferDismissalService transferDismissalService,
        IEventSubscriber eventSubscriber)
    {
        _channelId = channelId;
        _chatService = chatService ?? throw new ArgumentNullException(nameof(chatService));
        _queryService = queryService ?? throw new ArgumentNullException(nameof(queryService));
        _conversationStateService = conversationStateService ?? throw new ArgumentNullException(nameof(conversationStateService));
        ArgumentNullException.ThrowIfNull(draftStateService);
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
        _composerFactory = composerFactory ?? throw new ArgumentNullException(nameof(composerFactory));
        _emojiPickerViewModelFactory = emojiPickerViewModelFactory ?? throw new ArgumentNullException(nameof(emojiPickerViewModelFactory));
        _groupProfileQuery = groupProfileQuery ?? throw new ArgumentNullException(nameof(groupProfileQuery));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _inspectorActions = inspectorActions ?? throw new ArgumentNullException(nameof(inspectorActions));
        _launcher = launcherService ?? throw new ArgumentNullException(nameof(launcherService));
        _transferDismissal = transferDismissalService ?? throw new ArgumentNullException(nameof(transferDismissalService));
        ArgumentNullException.ThrowIfNull(eventSubscriber);

        var view = _messagesList.CreateView(x => x);
        view.AddTo(ref Bag);
        Messages = SynchronizationContext.Current != null
            ? view.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : view.ToNotifyCollectionChanged();
        Messages.AddTo(ref Bag);

        var rowsView = _transcriptRows.CreateView(x => x);
        rowsView.AddTo(ref Bag);
        TranscriptItems = SynchronizationContext.Current != null
            ? rowsView.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
            : rowsView.ToNotifyCollectionChanged();
        TranscriptItems.AddTo(ref Bag);

        var transfersView = _transfersList.CreateView(x => x);
        transfersView.AddTo(ref Bag);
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

        // Inspector drawer open state → header toggle active styling.
        if (_navigationService.IsInspectorOpen is { } inspectorOpen)
        {
            inspectorOpen
                .ObserveOnCurrentSynchronizationContext()
                .Subscribe(v => IsInspectorOpen = v)
                .AddTo(ref Bag);
        }

        // DESK-12: key rotation / verification events refresh the amber banner live.
        eventSubscriber.ObserveEvent<PeerIdentityKeyChangedEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .SubscribeAwait(async (evt, ct) =>
            {
                if (_remotePeerId == evt.PeerId)
                {
                    await RefreshSafetyNumberStateAsync(ct).ConfigureAwait(true);
                }
            }, AwaitOperation.Sequential)
            .AddTo(ref Bag);
        eventSubscriber.ObserveEvent<PeerVerificationChangedEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .SubscribeAwait(async (evt, ct) =>
            {
                if (_remotePeerId == evt.PeerId)
                {
                    await RefreshSafetyNumberStateAsync(ct).ConfigureAwait(true);
                }
            }, AwaitOperation.Sequential)
            .AddTo(ref Bag);

        // A3: peer-applied disappearing-timer changes refresh the header indicator live.
        eventSubscriber.ObserveEvent<ChannelDisappearingTimerChangedEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(evt =>
            {
                if (evt.ChannelId == _channelId)
                {
                    ApplyDisappearingTimer(evt.TimerSeconds);
                }
            })
            .AddTo(ref Bag);

        // A2: local marks and peer receipt applications refresh the transcript snapshot.
        eventSubscriber.ObserveEvent<ChannelMessagesReadEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(evt =>
            {
                if (evt.ChannelId == _channelId)
                {
                    _reloadCoordinator.TriggerReload();
                }
            })
            .AddTo(ref Bag);

        // History wipe must evict the whole transcript, not just the head window —
        // backward-paginated rows live outside _headWindowIds and would otherwise
        // linger after the clear.
        eventSubscriber.ObserveEvent<ChannelHistoryClearedEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(evt =>
            {
                if (evt.ChannelId != _channelId)
                {
                    return;
                }

                lock (_lock)
                {
                    foreach (var vm in _messagesList)
                    {
                        vm.Dispose();
                    }
                    _messagesList.Clear();
                    _modelsById.Clear();
                    _headWindowIds.Clear();
                    HasOlderMessages = false;
                    _unreadDividerMessageId = null;
                    _initialUnreadCount = 0;
                    _unreadCountCaptured = false;
                    _unreadDividerAnchored = false;
                    SyncTranscriptRows();
                }
            })
            .AddTo(ref Bag);

        // Per-channel composer resolved inside the channel's DI scope (SessionScopeFactory
        // pattern) — scoped deps (IChatService, IRelayedAttachmentUploadService) share the
        // channel lifetime and are disposed with the scope.
        Composer = _composerFactory.Create(channelId);
        Composer.MessageSent += OnComposerMessageSent;
        Composer.TransfersChanged += OnComposerTransfersChanged;
        Composer.ReviewSafetyNumberRequested += OnComposerReviewSafetyNumber;
        Composer.QuickEditRequested += OnComposerQuickEdit;
        Composer.EmojiPickerViewModelFactory = _emojiPickerViewModelFactory;

        UpdateConversationMetadata();
        SyncTranscriptRows();

        // Expiring message countdown timer & transfer polling: ticks every 1 second
        Observable.Interval(TimeSpan.FromSeconds(1), _timeProvider)
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => OnPeriodicTimerTick())
            .AddTo(ref Bag);

        // Read-receipt posture (A2 mutual reciprocity) + persisted disappearing timer (A3).
        _ = LoadReadReceiptPreferenceAsync();
        _ = RefreshDisappearingTimerAsync();

        // Initial message and transfer load
        _ = LoadInitialMessagesAsync();
        _ = RefreshTransfersAndPendingIntroductionsAsync();
    }

    /// <summary>Re-runs the paginated message query (e.g., after channel history was cleared).</summary>
    public void TriggerMessageReload() => _reloadCoordinator.TriggerReload();

    private void OnPeriodicTimerTick()
    {
        TickExpirations();
        if (HasActiveTransfers)
        {
            _ = RefreshTransfersAsync();
        }
    }

    // ----- Composer host integration ---------------------------------------------

    private void OnComposerMessageSent(object? sender, EventArgs e) => _reloadCoordinator.TriggerReload();

    private void OnComposerTransfersChanged(object? sender, EventArgs e) => _ = RefreshTransfersAsync();

    private void OnComposerReviewSafetyNumber(object? sender, EventArgs e) => OpenInspector();

    private void OnComposerQuickEdit(object? sender, EventArgs e)
    {
        ChatMessageViewModel? last;
        lock (_lock)
        {
            last = _messagesList.LastOrDefault(m =>
                m.IsOutgoing && !m.Model.IsTombstone && !m.Model.IsExpired);
        }

        if (last is not null)
        {
            Composer.BeginEdit(last.Model.ToSnapshot());
        }
    }

    // ----- Header ----------------------------------------------------------------

    /// <summary>Opens the right-anchored inspector drawer on this conversation's target.</summary>
    [RelayCommand]
    private void OpenInspector()
    {
        InspectorTarget target = Is1To1Conversation && _remotePeerId is { } pid
            ? new InspectorTarget(InspectorTargetKind.DirectPeer, pid)
            : new InspectorTarget(InspectorTargetKind.Group, new PublicIdentityId(_channelId.Value));
        _navigationService.OpenInspector(target);
    }

    /// <summary>Header panel toggle: opens the targeted inspector when closed, closes it when open.</summary>
    [RelayCommand]
    private void ToggleInspector()
    {
        if (IsInspectorOpen)
        {
            _navigationService.CloseInspector();
        }
        else
        {
            OpenInspector();
        }
    }

    // ----- Transcript sync --------------------------------------------------------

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

    /// <summary>Backward pagination: merges the page before the oldest loaded message.</summary>
    [RelayCommand]
    private async Task LoadOlderMessagesAsync()
    {
        if (IsLoadingOlder || !HasOlderMessages)
        {
            return;
        }

        ChatMessageViewModel? oldest;
        lock (_lock)
        {
            oldest = _messagesList.FirstOrDefault();
        }

        if (oldest is null)
        {
            return;
        }

        IsLoadingOlder = true;
        SyncTranscriptRows();
        try
        {
            var cursor = MessagePageCursor.Create(
                (ulong)oldest.Model.OrderingTimestampUtc.ToUnixTimeMilliseconds(),
                oldest.Id);
            var nowMs = (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            var page = await OffUiThread.RunAsync(
                    t => _queryService.GetMessagesAsync(_channelId, cursor, BackwardPageSize, nowMs, t))
                .ConfigureAwait(true);
            var cacheFlags = await ResolveAttachmentCacheFlagsAsync(page).ConfigureAwait(true);

            HasOlderMessages = page.Count >= BackwardPageSize;
            if (page.Count > 0)
            {
                MergeReadModels(page, cacheFlags);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load older messages for channel {ChannelId}", _channelId);
        }
        finally
        {
            IsLoadingOlder = false;
            SyncTranscriptRows();
        }
    }

    private void OnMessagesLoaded(IReadOnlyList<ChatMessageReadModel> readModels)
    {
        _ = RefreshTransfersAndPendingIntroductionsAsync();
        var previous = _pendingMerge;
        _pendingMerge = MergeAfterAsync(previous, readModels);
    }

    // Await-chaining (vs ContinueWith) keeps the merge synchronous when the flag
    // resolution completes inline — and serializes consecutive emissions in
    // production ordering.
    private async Task MergeAfterAsync(Task previous, IReadOnlyList<ChatMessageReadModel> readModels)
    {
        try
        {
            await previous.ConfigureAwait(true);
        }
        catch
        {
            // A faulted antecedent must not wedge the merge chain.
        }

        await ResolveAttachmentCacheFlagsAndMergeAsync(readModels).ConfigureAwait(true);
    }

    private async Task ResolveAttachmentCacheFlagsAndMergeAsync(IReadOnlyList<ChatMessageReadModel> readModels)
    {
        IReadOnlyDictionary<BlobId, bool> cacheFlags;
        try
        {
            cacheFlags = await ResolveAttachmentCacheFlagsAsync(readModels).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Attachment cache-flag resolution failed for channel {ChannelId}", _channelId);
            cacheFlags = new Dictionary<BlobId, bool>(0);
        }

        // Head-window eviction: rows dropped from the newest snapshot (tombstone sweep,
        // history clear) leave; backward-paginated rows live outside the window.
        var loadedIds = new HashSet<PayloadId>(readModels.Select(r => r.Id));
        lock (_lock)
        {
            foreach (var staleId in _headWindowIds.Where(id => !loadedIds.Contains(id)).ToList())
            {
                _modelsById.Remove(staleId);
                for (var i = _messagesList.Count - 1; i >= 0; i--)
                {
                    if (_messagesList[i].Id == staleId)
                    {
                        _messagesList[i].Dispose();
                        _messagesList.RemoveAt(i);
                        break;
                    }
                }
            }

            _headWindowIds = loadedIds;
            // A short head-window page means the channel's history is fully loaded —
            // default-off until a full page proves older messages may exist.
            HasOlderMessages = readModels.Count >= ChatReloadCoordinator.DefaultPageSize;
            MergeReadModelsLocked(readModels, cacheFlags);
            AnchorUnreadDivider();
            RecomputeAuthorHeaders();
            SyncTranscriptRows();
        }
    }

    /// <summary>
    /// Resolves per-blob local-cache presence off the UI thread — IsCachedLocally is
    /// sync-over-async chunk-store I/O and must not run inside the UI-thread merge loop.
    /// </summary>
    private async Task<IReadOnlyDictionary<BlobId, bool>> ResolveAttachmentCacheFlagsAsync(
        IReadOnlyList<ChatMessageReadModel> readModels)
    {
        var blobIds = readModels
            .SelectMany(m => m.Attachments)
            .Select(a => a.BlobId)
            .Distinct()
            .ToArray();
        if (blobIds.Length == 0)
        {
            return new Dictionary<BlobId, bool>(0);
        }

        return await OffUiThread.RunCpuAsync(() =>
        {
            var flags = new Dictionary<BlobId, bool>(blobIds.Length);
            foreach (var id in blobIds)
            {
                flags[id] = _blobStorage.IsCachedLocally(id);
            }
            return flags;
        }).ConfigureAwait(true);
    }

    /// <summary>Merges a non-head page (backward pagination): upsert + sorted-insert only.</summary>
    private void MergeReadModels(IReadOnlyList<ChatMessageReadModel> readModels, IReadOnlyDictionary<BlobId, bool> cacheFlags)
    {
        lock (_lock)
        {
            MergeReadModelsLocked(readModels, cacheFlags);
            AnchorUnreadDivider();
            RecomputeAuthorHeaders();
            SyncTranscriptRows();
        }
    }

    /// <summary>Upserts read models into <see cref="_messagesList"/>, keeping
    /// (OrderingTimestampUtc, Id) sorted order for delayed/decrypted deliveries.</summary>
    private void MergeReadModelsLocked(IReadOnlyList<ChatMessageReadModel> readModels, IReadOnlyDictionary<BlobId, bool> cacheFlags)
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        var myId = currentPersona?.IdentityId ?? default;
        var nowUtc = _timeProvider.GetUtcNow();
        var incomingAuthorIds = new HashSet<PublicIdentityId>();

        foreach (var readModel in readModels)
        {
            var isOutgoing = myId.IsValid && readModel.AuthorId == myId;
            var timestampUtc = DateTimeOffset.FromUnixTimeMilliseconds((long)readModel.TimestampUnixMs);
            var receivedAtUtc = readModel.ReceivedAtUnixMs.HasValue
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)readModel.ReceivedAtUnixMs.Value)
                : (DateTimeOffset?)null;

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
            var attachments = readModel.Attachments
                .Select(a => new ChatAttachmentModel(
                    a,
                    cacheFlags.TryGetValue(a.BlobId, out var cached) && cached,
                    timestampUtc))
                .ToList();

            DateTimeOffset? expiresAtUtc = readModel.ExpiresAtUnixMs.HasValue
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)readModel.ExpiresAtUnixMs.Value)
                : null;
            DateTimeOffset? editedAtUtc = readModel.EditedAtUnixMs.HasValue
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)readModel.EditedAtUnixMs.Value)
                : null;

            var linkPreview = readModel.LinkPreview is { } lp
                ? new LinkPreviewModel(lp.Title, lp.Description, lp.CanonicalUrl, lp.ThumbnailBlob is not null)
                : null;

            if (_modelsById.TryGetValue(readModel.Id, out var existing))
            {
                existing.Content = readModel.Content;
                existing.IsTombstone = readModel.IsTombstone;
                existing.DeliveryStatus = deliveryStatus;
                existing.Reactions = reactions;
                existing.AttachmentFileNames = attachmentNames;
                existing.Attachments = attachments;
                existing.EditedAtUtc = editedAtUtc;
                existing.ReplyPreview = ResolveReplyPreview(readModel, myId);
                existing.LinkPreview = linkPreview;
                if (expiresAtUtc.HasValue)
                {
                    existing.ExpiresAtUtc = expiresAtUtc;
                }
                existing.UpdateExpiration(nowUtc);
                continue;
            }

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
                attachmentNames,
                avatarBytes: null,
                attachments: attachments,
                editedAtUtc: editedAtUtc,
                replyPreview: ResolveReplyPreview(readModel, myId),
                linkPreview: linkPreview,
                receivedAtUtc: receivedAtUtc);

            model.UpdateExpiration(nowUtc);
            _modelsById[readModel.Id] = model;
            if (!isOutgoing)
            {
                incomingAuthorIds.Add(readModel.AuthorId);
            }

            var vm = new ChatMessageViewModel(
                model,
                actions: BuildMessageActions(),
                capReadAtDelivered: !_sendReadReceipts);
            _messagesList.Insert(FindInsertionIndex(model), vm);
        }

        if (incomingAuthorIds.Count > 0 && myId.IsValid)
        {
            _ = EnrichAuthorProfilesAsync(myId, incomingAuthorIds);
        }
    }

    /// <summary>Binary-search the (OrderingTimestampUtc, PayloadId) insertion slot.</summary>
    private int FindInsertionIndex(ChatMessageModel model)
    {
        var lo = 0;
        var hi = _messagesList.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            var other = _messagesList[mid].Model;
            var cmp = other.OrderingTimestampUtc.CompareTo(model.OrderingTimestampUtc);
            if (cmp == 0)
            {
                cmp = other.Id.CompareTo(model.Id);
            }

            if (cmp < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    /// <summary>Builds the quote-card preview for a reply, resolving the parent from the
    /// already-merged transcript when available (callers must hold <see cref="_lock"/>).</summary>
    private ReplyPreviewModel? ResolveReplyPreview(ChatMessageReadModel readModel, PublicIdentityId myId)
    {
        if (readModel.ReplyContext is not { } rc)
        {
            return null;
        }

        _modelsById.TryGetValue(rc.ParentPayloadId, out var parent);
        var parentName = parent?.AuthorDisplayName
            ?? (rc.ParentAuthorId == myId ? "You" : $"Peer {rc.ParentAuthorId.Value:N}"[..12]);
        var snippet = parent switch
        {
            null => "Original message unavailable",
            { IsTombstone: true } or { IsExpired: true } => "This message was deleted",
            _ => parent.Content.Length <= 96 ? parent.Content : parent.Content[..96] + "…",
        };
        return new ReplyPreviewModel(rc.ParentPayloadId, rc.ParentAuthorId, parentName, snippet);
    }

    /// <summary>Anchors the "N unread" divider to the first unread inbound row — once,
    /// at first non-empty load (callers must hold <see cref="_lock"/>).</summary>
    private void AnchorUnreadDivider()
    {
        if (_unreadDividerAnchored || _initialUnreadCount <= 0)
        {
            return;
        }

        var inbound = _messagesList.Where(m => !m.IsOutgoing).ToList();
        if (inbound.Count == 0)
        {
            return;
        }

        _unreadDividerMessageId = inbound[Math.Max(0, inbound.Count - _initialUnreadCount)].Id;
        _unreadDividerAnchored = true;
    }

    /// <summary>
    /// Rebuilds the heterogeneous row list keyed-in-place: load-more header, date
    /// separators, the unread divider, then one <see cref="ChatMessageViewModel"/> per VM.
    /// </summary>
    private void SyncTranscriptRows()
    {
        var desired = new List<IChatTranscriptItem>(_messagesList.Count + 4)
        {
            new TranscriptLoadMoreHeaderRow(IsLoadingOlder, HasOlderMessages)
        };

        DateTime? lastDate = null;
        foreach (var vm in _messagesList)
        {
            var localDate = vm.Model.OrderingTimestampUtc.ToLocalTime().Date;
            if (lastDate != localDate)
            {
                desired.Add(new TranscriptDateSeparatorRow(localDate));
                lastDate = localDate;
            }

            if (_unreadDividerMessageId.HasValue && vm.Id == _unreadDividerMessageId.Value)
            {
                desired.Add(new TranscriptUnreadDividerRow(_initialUnreadCount));
            }

            desired.Add(vm);
        }

        ObservableListDiff.SyncInPlace(_transcriptRows, desired, TranscriptRowKey);
        IsTranscriptEmpty = _messagesList.Count == 0;
    }

    private static object TranscriptRowKey(IChatTranscriptItem item) => item switch
    {
        TranscriptLoadMoreHeaderRow => "load-more",
        TranscriptUnreadDividerRow => "unread-divider",
        TranscriptDateSeparatorRow sep => ("sep", sep.Date.Date),
        ChatMessageViewModel msg => ("msg", msg.Id.Value),
        _ => item,
    };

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
            model.IsDirectMessage = Is1To1Conversation;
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
        var match = FindConversation();
        ObserveMetadataSource(match);
        if (match != null)
        {
            ConversationTitle = match.DisplayName;
            IsPendingOutbound = match.IsPendingOutbound;
            Is1To1Conversation = match.Kind == ConversationChannelKind.Direct;
            _remotePeerId = Is1To1Conversation ? match.PeerOrGroupId : null;
            ConversationAvatarBytes = match.AvatarBytes;
            HeaderIdentityKeyHex = (_remotePeerId is { } pid ? pid.Value : _channelId.Value).ToString("N");
            _ = RefreshSafetyNumberStateAsync(CancellationToken.None);

            // The open-time unread baseline for the transcript divider — captured before
            // the first mark-read clears the badge.
            if (!_unreadCountCaptured)
            {
                _unreadCountCaptured = true;
                _initialUnreadCount = match.UnreadCount;
            }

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

    private ConversationSummaryModel? FindConversation() =>
        _conversationStateService.Conversations.FirstOrDefault(c => c.ConversationId == _channelId);

    // In-place canonical mutations (SyncInPlace) don't emit ObserveChanged — subscribing
    // to the matched model's own PropertyChanged keeps the header title/avatar live.
    private ConversationSummaryModel? _metadataSource;

    private void ObserveMetadataSource(ConversationSummaryModel? match)
    {
        if (ReferenceEquals(_metadataSource, match))
        {
            return;
        }

        if (_metadataSource != null)
        {
            _metadataSource.PropertyChanged -= OnMetadataSourcePropertyChanged;
        }

        _metadataSource = match;

        if (_metadataSource != null)
        {
            _metadataSource.PropertyChanged += OnMetadataSourcePropertyChanged;
        }
    }

    private void OnMetadataSourcePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConversationSummaryModel.DisplayName)
            or nameof(ConversationSummaryModel.AvatarBytes)
            or nameof(ConversationSummaryModel.IsPendingOutbound)
            or nameof(ConversationSummaryModel.DeliveryStatus))
        {
            UpdateConversationMetadata();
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

    // ----- Read receipts & disappearing timer --------------------------------------

    /// <summary>A2: one-time posture read — when receipts are withheld, peer Read ticks cap at Delivered.</summary>
    private async Task LoadReadReceiptPreferenceAsync()
    {
        try
        {
            var pref = await OffUiThread.RunAsync(
                    t => _settingsRepository.GetReadReceiptPreferenceAsync(t))
                .ConfigureAwait(true);
            _sendReadReceipts = pref == ReadReceiptPreference.Send;

            lock (_lock)
            {
                foreach (var vm in _messagesList)
                {
                    vm.ApplyReadReceiptCap(!_sendReadReceipts);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load read-receipt preference for channel {ChannelId}", _channelId);
        }
    }

    /// <summary>
    /// Marks the visible tail read (A2): the transcript invokes this when pinned + window
    /// active. Local marking always runs; the wire receipt honors the persisted
    /// <see cref="ReadReceiptPreference"/> (mutual reciprocity).
    /// </summary>
    [RelayCommand]
    private async Task MarkTailReadAsync()
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona is null || !persona.IdentityId.IsValid)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        if (now - _lastMarkReadRequest < MarkReadThrottle)
        {
            return;
        }
        _lastMarkReadRequest = now;

        PayloadId tailId;
        lock (_lock)
        {
            tailId = _messagesList.Count > 0 ? _messagesList[^1].Id : default;
        }

        if (!tailId.IsValid)
        {
            return;
        }

        var match = FindConversation();
        var recipientId = match is { Kind: ConversationChannelKind.Direct }
            ? match.PeerOrGroupId
            : (PublicIdentityId?)null;

        var policy = _sendReadReceipts ? ReadReceiptPolicy.Send : ReadReceiptPolicy.LocalOnly;
        var command = new MarkAsReadCommand(
            _channelId,
            persona.IdentityId,
            tailId,
            recipientId,
            DeviceId.Primary,
            DeliveryRoute.RelayedOneToOne,
            policy);

        try
        {
            var result = await OffUiThread.RunAsync(
                    t => _chatService.MarkAsReadAsync(command, t).AsTask())
                .ConfigureAwait(true);
            if (result.IsFailure)
            {
                _logger.LogWarning("Failed to mark channel {ChannelId} read: {Error}", _channelId, result.Error.Description);
            }
            else
            {
                // The read boundary passed — drop the divider anchor so the row
                // disappears on the next transcript sync.
                lock (_lock)
                {
                    _unreadDividerMessageId = null;
                }
                SyncTranscriptRows();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to mark channel {ChannelId} read", _channelId);
        }
    }

    /// <summary>A3: loads the persisted channel timer for the header indicator.</summary>
    private async Task RefreshDisappearingTimerAsync()
    {
        try
        {
            uint? seconds;
            if (Is1To1Conversation)
            {
                seconds = await OffUiThread.RunAsync(
                        t => _inspectorActions.GetDirectChannelTimerAsync(_channelId, t))
                    .ConfigureAwait(true);
            }
            else
            {
                var profile = await OffUiThread.RunAsync(
                        t => _groupProfileQuery.GetGroupProfileAsync(_channelId, t))
                    .ConfigureAwait(true);
                seconds = profile?.DisappearingMessageTimerSeconds;
            }

            ApplyDisappearingTimer(seconds);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load disappearing timer for channel {ChannelId}", _channelId);
        }
    }

    private void ApplyDisappearingTimer(uint? seconds)
    {
        IsExpiringMessagesEnabled = seconds is > 0;
        ExpiringTimerLabel = FormatTimerLabel(seconds);
    }

    private static string FormatTimerLabel(uint? seconds) => seconds switch
    {
        null or 0 => "Off",
        30 => "30s",
        300 => "5m",
        3600 => "1h",
        86400 => "1d",
        604800 => "1w",
        2419200 => "4w",
        { } s => $"{s}s",
    };

    /// <summary>
    /// Signal-style expiration sweep: expired messages vanish from the transcript
    /// (no tombstone remnant) rather than lingering as placeholders.
    /// </summary>
    private void TickExpirations()
    {
        var nowUtc = _timeProvider.GetUtcNow();
        var removed = false;
        lock (_lock)
        {
            for (var i = _messagesList.Count - 1; i >= 0; i--)
            {
                var vm = _messagesList[i];
                vm.Model.UpdateExpiration(nowUtc);
                if (vm.Model.IsExpired)
                {
                    _modelsById.Remove(vm.Id);
                    _messagesList.RemoveAt(i);
                    vm.Dispose();
                    removed = true;
                }
            }

            if (removed)
            {
                RecomputeAuthorHeaders();
                SyncTranscriptRows();
            }
        }
    }

    // ----- Per-message actions (bubble hover pill + context menu) ------------------

    private ChatMessageActions BuildMessageActions() => new(
        OnToggleReaction: HandleToggleReactionAsync,
        OnReply: vm =>
        {
            Composer.BeginReply(vm.Model.ToSnapshot());
            return Task.CompletedTask;
        },
        OnEdit: vm =>
        {
            if (vm.IsOutgoing && !vm.Model.IsTombstone && !vm.Model.IsExpired)
            {
                Composer.BeginEdit(vm.Model.ToSnapshot());
            }

            return Task.CompletedTask;
        },
        OnCopy: vm => _clipboardService.SetTextAsync(vm.Model.Content),
        OnRetrySend: HandleRetrySendAsync,
        OnDownloadAttachment: HandleDownloadAttachmentAsync,
        OnJumpToReplyTarget: vm =>
        {
            if (vm.Model.ReplyPreview?.ParentPayloadId is { IsValid: true } parentId)
            {
                JumpToMessageRequested?.Invoke(parentId);
            }

            return Task.CompletedTask;
        },
        OnDelete: HandleDeleteMessageAsync);

    /// <summary>A1: toggles the reaction — removes when the local user already reacted, else adds.</summary>
    private async Task HandleToggleReactionAsync(ChatMessageViewModel msgVm, Emoji emoji)
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid) return;

        var conversation = FindConversation();
        var recipientId = conversation is { Kind: ConversationChannelKind.Direct }
            ? conversation.PeerOrGroupId
            : (PublicIdentityId?)null;
        var route = DeliveryRoute.RelayedOneToOne;

        var alreadyReacted = msgVm.Model.Reactions
            .Any(r => r.Emoji.Value == emoji.Value && r.HasLocalUserReacted);

        DomainResult result;
        if (alreadyReacted)
        {
            result = await OffUiThread.RunAsync(t => _chatService.RemoveReactionAsync(
                new RemoveReactionCommand(
                    msgVm.Id,
                    _channelId,
                    currentPersona.IdentityId,
                    recipientId,
                    DeviceId.Primary,
                    route,
                    emoji), t).AsTask()).ConfigureAwait(true);
        }
        else
        {
            result = await OffUiThread.RunAsync(t => _chatService.AddReactionAsync(
                new AddReactionCommand(
                    msgVm.Id,
                    _channelId,
                    currentPersona.IdentityId,
                    recipientId,
                    DeviceId.Primary,
                    route,
                    emoji), t).AsTask()).ConfigureAwait(true);
        }

        if (result.IsFailure)
        {
            _toastService.Show("Couldn't update reaction", ToastKind.Error);
        }

        _reloadCoordinator.TriggerReload();
    }

    /// <summary>Re-dispatches the content of a failed optimistic send via the normal send path.</summary>
    private async Task HandleRetrySendAsync(ChatMessageViewModel msgVm)
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid) return;

        var conversation = FindConversation();
        var recipientId = conversation is { Kind: ConversationChannelKind.Direct }
            ? conversation.PeerOrGroupId
            : (PublicIdentityId?)null;

        var command = new SendMessageCommand(
            _channelId,
            currentPersona.IdentityId,
            recipientId,
            DeviceId.Primary,
            DeliveryRoute.RelayedOneToOne,
            msgVm.Model.Content);

        var result = await OffUiThread.RunAsync(t => _chatService.SendMessageAsync(command, t).AsTask()).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _logger.LogWarning("Retry send failed for message {PayloadId}: {Error}", msgVm.Id, result.Error.Description);
            _toastService.Show("Message could not be sent", ToastKind.Error);
        }

        _reloadCoordinator.TriggerReload();
    }

    /// <summary>
    /// Click-to-download an attachment card: pick a destination folder, then fetch +
    /// decrypt + verify via <see cref="IBlobStorageService"/> (resolved from the channel
    /// scope). Inline bytes skip the network entirely; out-of-band blobs on a relay this
    /// persona is not linked to get an IP-disclosure consent prompt first
    /// ([HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK]).
    /// </summary>
    private async Task HandleDownloadAttachmentAsync(ChatMessageViewModel msgVm, ChatAttachmentModel attachment)
    {
        var blob = attachment.Attachment.OutOfBandReference;
        var inline = attachment.Attachment.InlineBytes;

        // The consent prompt applies only to unlinked relays; IsCachedLocally is a
        // merge-time snapshot, so re-probe at click time — DownloadBlobAsync silently
        // falls back to network on a cache miss [HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK].
        var isUnlinkedRelay = blob is not null && !string.IsNullOrEmpty(blob.RelayEndpointUri)
            && !IsLinkedRelayUri(blob.RelayEndpointUri);
        var consentGranted = false;

        if (isUnlinkedRelay)
        {
            var cachedNow = await OffUiThread.RunCpuAsync(
                    () => _blobStorage.IsCachedLocally(blob!.Id))
                .ConfigureAwait(true);
            if (!cachedNow)
            {
                consentGranted = await ShowRelayConsentAsync(attachment, blob!.RelayEndpointUri!)
                    .ConfigureAwait(true);
                if (!consentGranted)
                {
                    return;
                }
            }
        }

        var extension = Path.GetExtension(attachment.SuggestedFileName);
        if (string.IsNullOrEmpty(extension))
        {
            extension = AttachmentFileNames.ExtensionFor(attachment.MimeType);
        }
        var savedPath = await _filePickerService.SaveFileAsync(
                $"Save {attachment.DisplayName}",
                attachment.SuggestedFileName,
                extension,
                AttachmentFileNames.TypeLabel(attachment.MimeType))
            .ConfigureAwait(true);
        if (string.IsNullOrEmpty(savedPath))
        {
            return;
        }

        try
        {
            Stream content;
            if (blob is not null)
            {
                // Eviction can occur while the Save-As dialog is open; if consent was
                // skipped because the blob was cached at click time, re-verify before
                // any fetch can dial the unlinked relay.
                if (isUnlinkedRelay && !consentGranted)
                {
                    var stillCached = await OffUiThread.RunCpuAsync(
                            () => _blobStorage.IsCachedLocally(blob.Id))
                        .ConfigureAwait(true);
                    if (!stillCached)
                    {
                        consentGranted = await ShowRelayConsentAsync(attachment, blob.RelayEndpointUri!)
                            .ConfigureAwait(true);
                        if (!consentGranted)
                        {
                            return;
                        }
                    }
                }

                var download = await OffUiThread.RunAsync(
                        t => _blobStorage.DownloadBlobAsync(
                            new BlobDownloadRequest(blob, _remotePeerId), ct: t).AsTask())
                    .ConfigureAwait(true);
                if (download.IsFailure)
                {
                    _logger.LogWarning("Attachment download failed for {FileName}: {Error}",
                        attachment.DisplayName, download.Error.Description);
                    _toastService.Show($"Could not download {attachment.DisplayName}", ToastKind.Error);
                    return;
                }

                content = download.Value!.ContentStream;
            }
            else if (inline is { } inlineBytes)
            {
                content = new MemoryStream(inlineBytes.ToArray());
            }
            else
            {
                _toastService.Show($"{attachment.DisplayName} has no downloadable content", ToastKind.Warning);
                return;
            }

            await using (content)
            {
                await OffUiThread.RunAsync(async t =>
                {
                    await using var file = new FileStream(savedPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    await content.CopyToAsync(file, t).ConfigureAwait(false);
                }).ConfigureAwait(true);
            }

            // The blob is now local — flip the action pill from Download to Save.
            msgVm.Model.Attachments = msgVm.Model.Attachments
                .Select(a => a.Attachment.BlobId == attachment.Attachment.BlobId
                    ? a with { IsCachedLocally = true }
                    : a)
                .ToList();

            _toastService.Show($"Saved {Path.GetFileName(savedPath)}", ToastKind.Success);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Attachment download failed for {FileName}", attachment.DisplayName);
            _toastService.Show($"Could not download {attachment.DisplayName}", ToastKind.Error);
        }
    }

    /// <summary>Prompts for IP-disclosure consent before dialing an unlinked relay.</summary>
    private async Task<bool> ShowRelayConsentAsync(ChatAttachmentModel attachment, string relayEndpointUri)
    {
        var result = await _dialogService.ShowAsync(new DialogRequest(
            "External Relay Attachment",
            $"Download {attachment.DisplayName} from unlinked Relay '{relayEndpointUri}'? Connecting discloses your IP address to that Relay.",
            "Download",
            "Skip")).ConfigureAwait(true);
        return result == DialogResult.Primary;
    }

    /// <summary>True when the blob endpoint matches a relay this persona is already linked to.</summary>
    private bool IsLinkedRelayUri(string relayEndpointUri)
    {
        try
        {
            var linkedRelays = _relayStateService.Relays
                .Select(r => r.Endpoint)
                .ToArray();
            return TrustedEndpointValidator.Validate(
                    relayEndpointUri, channelRelayEndpoint: null, linkedRelays)
                == EndpointValidationResult.AllowedTrusted;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task HandleDeleteMessageAsync(ChatMessageViewModel msgVm)
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid) return;

        var conversation = FindConversation();
        var route = DeliveryRoute.RelayedOneToOne;

        var command = new DeleteMessageCommand(
            TargetPayloadId: msgVm.Id,
            ChannelId: _channelId,
            RequestedBy: currentPersona.IdentityId,
            RecipientIdentityId: conversation is { Kind: ConversationChannelKind.Direct } ? conversation.PeerOrGroupId : null,
            RecipientDeviceId: DeviceId.Primary,
            Route: route);

        var result = await OffUiThread.RunAsync(t => _chatService.DeleteMessageAsync(command, t).AsTask()).ConfigureAwait(true);
        if (result.IsFailure)
        {
            _toastService.Show("Message could not be deleted", ToastKind.Error);
        }

        _reloadCoordinator.TriggerReload();
    }

    #region File Transfer Operations

    public async Task AcceptTransferAsync(TransferSessionId sessionId)
    {
        var match = FindConversation();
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

    /// <summary>
    /// Thin orchestrator: fetch all sessions → load dismissed ids → reconcile the strip
    /// → update the header summary → prune stale dismissal ids. Each stage is a private step.
    /// </summary>
    public async Task RefreshTransfersAsync()
    {
        try
        {
            var all = await _fileTransferQueryService.GetAllTransfersAsync().ConfigureAwait(true);
            var dismissed = await _transferDismissal.GetDismissedAsync().ConfigureAwait(true);
            ReconcileTransfers(all, dismissed);
            UpdateTransfersSummary();

            // Prune against the unfiltered session set — pruning against _transfersList
            // (channel- and dismissal-filtered) would delete every stored id and resurrect
            // all dismissed transfers on the next refresh.
            _ = _transferDismissal.PruneAsync(all.Select(t => t.SessionId));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error refreshing file transfers for channel {ChannelId}", _channelId);
        }
    }

    /// <summary>Channel + dismissal filter, then add/update/remove the strip rows under the lock.</summary>
    private void ReconcileTransfers(
        IReadOnlyList<TransferSessionReadModel> all,
        IReadOnlySet<TransferSessionId> dismissed)
    {
        var match = FindConversation();
        var recipientId = match?.PeerOrGroupId;

        var relevant = all.Where(t =>
            ((t.ChannelId.HasValue && t.ChannelId.Value == _channelId) ||
            (!t.ChannelId.HasValue && recipientId.HasValue && recipientId.Value.IsValid && t.InitiatorId == recipientId.Value))
            && !dismissed.Contains(t.SessionId)).ToList();

        lock (_transfersLock)
        {
            var existingById = _transfersList.ToDictionary(t => t.SessionId);
            var activeIds = new HashSet<TransferSessionId>();
            var sawNewItem = false;
            var sawPendingConsent = false;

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
                        onStopSeeding: StopSeedingAsync,
                        localRootPath: model.LocalRootPath,
                        onDismiss: DismissTransferAsync,
                        onOpenFolder: OpenTransferFolderAsync,
                        onReveal: RevealTransferAsync);

                    _transfersList.Add(newItem);
                    sawNewItem = true;
                }

                if (model.Status == TransferSessionState.PendingConsent)
                {
                    sawPendingConsent = true;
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

            // First load only: a chat reopened with only terminal transfers starts collapsed.
            if (!_transfersExpansionInitialized)
            {
                _transfersExpansionInitialized = true;
                if (_transfersList.Count > 0 && _transfersList.All(t =>
                        t.Status is TransferSessionState.Completed
                        or TransferSessionState.Failed
                        or TransferSessionState.Cancelled))
                {
                    IsTransfersExpanded = false;
                }
            }

            // New arrivals or consent-needing rows always pull the strip open.
            if (sawNewItem || sawPendingConsent)
            {
                IsTransfersExpanded = true;
            }
        }
    }

    /// <summary>Single funnel for all strip header state — count, aggregate speed, dismiss affordance.</summary>
    private void UpdateTransfersSummary()
    {
        lock (_transfersLock)
        {
            var n = _transfersList.Count;
            HasActiveTransfers = n > 0;

            var label = n == 1 ? "1 transfer" : $"{n} transfers";
            var bps = _transfersList.Where(t => t.Status == TransferSessionState.InFlight).Sum(t => t.SpeedBps);
            if (bps > 0)
            {
                label += $" · {FileTransferItemViewModel.FormatBytes((long)bps)}/s";
            }
            else if (n > 0 && _transfersList.All(t => t.IsCompleted))
            {
                label = $"{n} completed";
            }

            TransfersSummaryText = label;
            HasDismissibleTransfers = _transfersList.Any(t => t.CanDismiss);
        }
    }

    /// <summary>Persist the dismissal, then drop the row immediately so the strip never goes stale.</summary>
    public async Task DismissTransferAsync(TransferSessionId sessionId)
    {
        await _transferDismissal.DismissAsync(sessionId).ConfigureAwait(true);
        lock (_transfersLock)
        {
            var item = _transfersList.FirstOrDefault(t => t.SessionId == sessionId);
            if (item is not null)
            {
                item.Dispose();
                _transfersList.Remove(item);
            }
        }

        UpdateTransfersSummary();
    }

    /// <summary>Opens inside the transfer's local folder (completed rows with local output).</summary>
    public async Task OpenTransferFolderAsync(TransferSessionId sessionId)
    {
        RootDirectoryPath? root;
        lock (_transfersLock)
        {
            root = _transfersList.FirstOrDefault(t => t.SessionId == sessionId)?.LocalRootPath;
        }

        if (root is null)
        {
            return;
        }

        if (!await _launcher.OpenDirectoryAsync(root.Value).ConfigureAwait(true))
        {
            _toastService.Show("Transfer output no longer exists on disk", ToastKind.Warning);
        }
    }

    /// <summary>Highlights the transfer's local folder in its parent directory (explorer /select).</summary>
    public async Task RevealTransferAsync(TransferSessionId sessionId)
    {
        RootDirectoryPath? root;
        lock (_transfersLock)
        {
            root = _transfersList.FirstOrDefault(t => t.SessionId == sessionId)?.LocalRootPath;
        }

        if (root is null)
        {
            return;
        }

        if (!await _launcher.RevealInFileManagerAsync(root).ConfigureAwait(true))
        {
            _toastService.Show("Transfer output no longer exists on disk", ToastKind.Warning);
        }
    }

    /// <summary>Dismiss-all-finished: one atomic settings write, then strip removal under the lock.</summary>
    [RelayCommand]
    private async Task DismissAllCompletedAsync()
    {
        List<TransferSessionId> ids;
        lock (_transfersLock)
        {
            ids = _transfersList.Where(t => t.CanDismiss).Select(t => t.SessionId).ToList();
        }

        if (ids.Count == 0)
        {
            return;
        }

        await _transferDismissal.DismissManyAsync(ids).ConfigureAwait(true);
        lock (_transfersLock)
        {
            var dismissedIds = ids.ToHashSet();
            for (int i = _transfersList.Count - 1; i >= 0; i--)
            {
                if (dismissedIds.Contains(_transfersList[i].SessionId))
                {
                    _transfersList[i].Dispose();
                    _transfersList.RemoveAt(i);
                }
            }
        }

        UpdateTransfersSummary();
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
            var match = FindConversation();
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
        if (_metadataSource != null)
        {
            _metadataSource.PropertyChanged -= OnMetadataSourcePropertyChanged;
            _metadataSource = null;
        }

        Composer.MessageSent -= OnComposerMessageSent;
        Composer.TransfersChanged -= OnComposerTransfersChanged;
        Composer.ReviewSafetyNumberRequested -= OnComposerReviewSafetyNumber;
        Composer.QuickEditRequested -= OnComposerQuickEdit;
        Composer.EmojiPickerViewModelFactory = null;
        Composer.Dispose();

        TeardownTransfersOnLock();

        lock (_lock)
        {
            foreach (var vm in _messagesList)
            {
                vm.Dispose();
            }
            _messagesList.Clear();
            _modelsById.Clear();
            _transcriptRows.Clear();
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
