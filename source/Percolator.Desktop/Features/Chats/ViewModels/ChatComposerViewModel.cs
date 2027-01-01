// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.ViewModels;

using System;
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
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Desktop.Common;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Threading;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using R3;

/// <summary>
/// ViewModel for the unified composer card. Owns composition state (text, caret, staged
/// attachments, reply/edit context), gating (pending acceptance, safety-number review),
/// enter-behavior state, the P2P IP-disclosure consent flow, and volatile draft persistence.
/// <para>
/// Integration contract (Wave 3): the host view model holds a <c>ChatComposerViewModel</c>
/// instance (constructed via <see cref="Microsoft.Extensions.DependencyInjection.ActivatorUtilities"/>
/// inside the per-channel session scope), forwards <c>MessageSent</c>/<c>TransfersChanged</c>,
/// pushes reply/edit mode via <see cref="BeginReply"/>/<see cref="BeginEdit"/>, and reacts to
/// <see cref="ReviewSafetyNumberRequested"/>/<see cref="QuickEditRequested"/>/<see cref="EmojiPickerRequested"/>.
/// </para>
/// </summary>
public partial class ChatComposerViewModel : ViewModelBase
{
    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    private readonly ChannelId _channelId;
    private readonly IChatService _chatService;
    private readonly IConversationStateService _conversationStateService;
    private readonly IChatDraftStateService _draftStateService;
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly IRelayedAttachmentUploadService _relayedAttachmentUploads;
    private readonly IFilePickerService _filePickerService;
    private readonly IDesktopSettingsRepository _settingsRepository;
    private readonly IFileTransferActionHandler _fileTransferActionHandler;
    private readonly IToastService _toastService;
    private readonly IRelayStateService _relayStateService;
    private readonly IPeerContactQueryService _peerContactQueryService;
    private readonly ILogger<ChatComposerViewModel> _logger;

    private PublicIdentityId? _remotePeerId;
    private string? _preEditText;
    private int _preEditCaretIndex;

    /// <summary>Fraction of <see cref="ChatMessage.MaxContentLength"/> at which the length counter appears.</summary>
    internal const double CounterVisibleThresholdRatio = 0.8;

    /// <summary>Fraction of <see cref="ChatMessage.MaxContentLength"/> at which the counter turns warning.</summary>
    internal const double CounterWarningThresholdRatio = 0.95;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CharacterCount))]
    [NotifyPropertyChangedFor(nameof(CharacterCounterText))]
    [NotifyPropertyChangedFor(nameof(IsCharacterCounterVisible))]
    [NotifyPropertyChangedFor(nameof(IsCounterWarning))]
    [NotifyPropertyChangedFor(nameof(IsCounterCritical))]
    [NotifyPropertyChangedFor(nameof(CanSendMessage))]
    [NotifyCanExecuteChangedFor(nameof(SendMessageCommand))]
    private string _composerText = string.Empty;

    [ObservableProperty]
    private int _caretIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsContextBannerVisible))]
    [NotifyPropertyChangedFor(nameof(ContextBannerText))]
    [NotifyPropertyChangedFor(nameof(ContextBannerDetail))]
    [NotifyPropertyChangedFor(nameof(ContextBannerGlyph))]
    [NotifyPropertyChangedFor(nameof(IsContextBannerDismissible))]
    private ComposerMode _mode = ComposerMode.Compose;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Gate))]
    [NotifyPropertyChangedFor(nameof(IsInputEnabled))]
    [NotifyPropertyChangedFor(nameof(CanSendMessage))]
    [NotifyPropertyChangedFor(nameof(IsContextBannerVisible))]
    [NotifyPropertyChangedFor(nameof(ContextBannerText))]
    [NotifyPropertyChangedFor(nameof(ContextBannerDetail))]
    [NotifyPropertyChangedFor(nameof(ContextBannerGlyph))]
    [NotifyPropertyChangedFor(nameof(IsContextBannerDismissible))]
    [NotifyPropertyChangedFor(nameof(IsContextBannerUrgent))]
    [NotifyPropertyChangedFor(nameof(IsReviewActionVisible))]
    [NotifyCanExecuteChangedFor(nameof(SendMessageCommand))]
    [NotifyCanExecuteChangedFor(nameof(SendFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(AttachFilesCommand))]
    private bool _isPendingOutbound;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Gate))]
    [NotifyPropertyChangedFor(nameof(IsInputEnabled))]
    [NotifyPropertyChangedFor(nameof(CanSendMessage))]
    [NotifyPropertyChangedFor(nameof(IsContextBannerVisible))]
    [NotifyPropertyChangedFor(nameof(ContextBannerText))]
    [NotifyPropertyChangedFor(nameof(ContextBannerDetail))]
    [NotifyPropertyChangedFor(nameof(ContextBannerGlyph))]
    [NotifyPropertyChangedFor(nameof(IsContextBannerDismissible))]
    [NotifyPropertyChangedFor(nameof(IsContextBannerUrgent))]
    [NotifyPropertyChangedFor(nameof(IsReviewActionVisible))]
    [NotifyCanExecuteChangedFor(nameof(SendMessageCommand))]
    [NotifyCanExecuteChangedFor(nameof(SendFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(AttachFilesCommand))]
    private bool _safetyNumberNeedsApproval;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendMessageCommand))]
    [NotifyCanExecuteChangedFor(nameof(SendFileCommand))]
    private bool _isSending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InputWatermark))]
    private ComposerEnterBehavior _enterBehavior = ComposerEnterBehavior.SendOnEnter;

    [ObservableProperty]
    private bool _isP2pDisclosureBannerVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(P2pDisclosureMessage))]
    private string _p2pDisclosurePeerName = "Peer";

    [ObservableProperty]
    private bool _p2pDisclosureOptOut;

    /// <summary>Staged relayed attachments rendered as chips; streams are owned by this VM and disposed on removal/dispose.</summary>
    public ObservableList<PendingAttachmentModel> ComposerAttachments { get; } = new();

    public ChatComposerViewModel(
        ChannelId channelId,
        IChatService chatService,
        IConversationStateService conversationStateService,
        IChatDraftStateService draftStateService,
        ICurrentPersonaService currentPersonaService,
        IRelayedAttachmentUploadService relayedAttachmentUploadService,
        IFilePickerService filePickerService,
        IDesktopSettingsRepository settingsRepository,
        IFileTransferActionHandler fileTransferActionHandler,
        IToastService toastService,
        IRelayStateService relayStateService,
        IPeerContactQueryService peerContactQueryService,
        IEventSubscriber eventSubscriber,
        ILogger<ChatComposerViewModel> logger)
    {
        _channelId = channelId;
        _chatService = chatService ?? throw new ArgumentNullException(nameof(chatService));
        _conversationStateService = conversationStateService ?? throw new ArgumentNullException(nameof(conversationStateService));
        _draftStateService = draftStateService ?? throw new ArgumentNullException(nameof(draftStateService));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _relayedAttachmentUploads = relayedAttachmentUploadService ?? throw new ArgumentNullException(nameof(relayedAttachmentUploadService));
        _filePickerService = filePickerService ?? throw new ArgumentNullException(nameof(filePickerService));
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _fileTransferActionHandler = fileTransferActionHandler ?? throw new ArgumentNullException(nameof(fileTransferActionHandler));
        _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        _relayStateService = relayStateService ?? throw new ArgumentNullException(nameof(relayStateService));
        _peerContactQueryService = peerContactQueryService ?? throw new ArgumentNullException(nameof(peerContactQueryService));
        ArgumentNullException.ThrowIfNull(eventSubscriber);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        ComposerAttachments.CollectionChanged += OnAttachmentsChanged;

        _conversationStateService.Conversations.ObserveChanged()
            .ObserveOnCurrentSynchronizationContext()
            .Subscribe(_ => RefreshConversationState())
            .AddTo(ref Bag);

        // Safety-number events that only carry the peer id: re-query our own gate state.
        eventSubscriber.ObserveEvent<PeerIdentityKeyChangedEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .SubscribeAwait(async (evt, ct) =>
            {
                if (_remotePeerId is { } peer && evt.PeerId == peer)
                {
                    await RefreshSafetyNumberStateAsync(ct).ConfigureAwait(true);
                }
            }, AwaitOperation.Sequential)
            .AddTo(ref Bag);
        eventSubscriber.ObserveEvent<PeerVerificationChangedEvent>()
            .ObserveOnCurrentSynchronizationContext()
            .SubscribeAwait((evt, ct) =>
            {
                if (_remotePeerId is { } peer && evt.PeerId == peer)
                {
                    SafetyNumberNeedsApproval = evt.NeedsApproval;
                }

                return ValueTask.CompletedTask;
            }, AwaitOperation.Sequential)
            .AddTo(ref Bag);

        RestoreVolatileDraft();
        RefreshConversationState();
        _ = LoadEnterBehaviorAsync();
    }

    #region Computed state

    /// <summary>Current gate. Safety-number review takes precedence over pending acceptance.</summary>
    public ComposerGate Gate =>
        SafetyNumberNeedsApproval ? ComposerGate.SafetyNumberChanged
        : IsPendingOutbound ? ComposerGate.PendingAcceptance
        : ComposerGate.Ready;

    /// <summary>Text entry is enabled unless the outbound connection is still pending acceptance.</summary>
    public bool IsInputEnabled => Gate != ComposerGate.PendingAcceptance;

    public bool CanSendMessage =>
        Gate == ComposerGate.Ready &&
        !IsSending &&
        ComposerText.Length <= ChatMessage.MaxContentLength &&
        (!string.IsNullOrWhiteSpace(ComposerText) || ComposerAttachments.Count > 0);

    /// <summary>True while relayed attachment chips are staged.</summary>
    public bool HasPendingAttachments => ComposerAttachments.Count > 0;

    /// <summary>Whether the last Enter press should send (true) or insert a newline (false, Ctrl+Enter sends).</summary>
    public bool EnterKeySends => EnterBehavior == ComposerEnterBehavior.SendOnEnter;

    /// <summary>Watermark keeps the keyboard contract discoverable without extra chrome.</summary>
    public string InputWatermark =>
        EnterBehavior == ComposerEnterBehavior.SendOnEnter
            ? "Message… (Enter to send, Shift+Enter for a new line)"
            : "Message… (Ctrl+Enter to send)";

    public int CharacterCount => ComposerText.Length;

    public int MaxComposerLength => ChatMessage.MaxContentLength;

    public bool IsCharacterCounterVisible =>
        CharacterCount >= (int)(MaxComposerLength * CounterVisibleThresholdRatio);

    public bool IsCounterWarning =>
        CharacterCount >= (int)(MaxComposerLength * CounterWarningThresholdRatio);

    public bool IsCounterCritical => CharacterCount >= MaxComposerLength;

    public string CharacterCounterText => $"{CharacterCount:N0} / {MaxComposerLength:N0}";

    #endregion

    #region Context banner

    public bool IsContextBannerVisible => Gate != ComposerGate.Ready || Mode != ComposerMode.Compose;

    /// <summary>The ✕ affordance only exists for user-dismissible modes (reply/edit); gate banners are not dismissible.</summary>
    public bool IsContextBannerDismissible => Gate == ComposerGate.Ready && Mode != ComposerMode.Compose;

    public bool IsContextBannerUrgent => Gate == ComposerGate.SafetyNumberChanged;

    public bool IsReviewActionVisible => Gate == ComposerGate.SafetyNumberChanged;

    public string ContextBannerGlyph => Gate == ComposerGate.SafetyNumberChanged
        ? "⚠"
        : Mode switch
        {
            ComposerMode.Reply => "↩",
            ComposerMode.Edit => "✎",
            _ => "⏳",
        };

    public string ContextBannerText => Gate == ComposerGate.SafetyNumberChanged
        ? "Safety number changed — review before sending"
        : Gate == ComposerGate.PendingAcceptance
            ? "Waiting for peer to accept…"
            : Mode switch
            {
                ComposerMode.Reply reply => $"Replying to {reply.Target.AuthorDisplayName}",
                ComposerMode.Edit => "Editing message",
                _ => string.Empty,
            };

    public string? ContextBannerDetail =>
        Mode is ComposerMode.Reply reply ? $"“{Truncate(reply.Target.Content, 96)}”" : null;

    public string P2pDisclosureMessage =>
        $"Direct P2P file transfer connects directly to {P2pDisclosurePeerName} (and group swarm peers) without relaying through the Exchange. This reveals your IP address to participating peers.";

    #endregion

    #region Host integration events (Wave 3 wiring points)

    /// <summary>Raised after a message (or edit) was accepted by the app service; the host refreshes message state.</summary>
    public event EventHandler? MessageSent;

    /// <summary>Raised after a P2P transfer was initiated; the host refreshes the transfers list.</summary>
    public event EventHandler? TransfersChanged;

    /// <summary>Raised when the emoji button is pressed; the host opens the emoji picker anchored to the button and calls <see cref="InsertEmoji"/> with the pick.</summary>
    public event EventHandler? EmojiPickerRequested;

    /// <summary>Raised when the safety-number banner's Review affordance is pressed; the host opens Contact Info.</summary>
    public event EventHandler? ReviewSafetyNumberRequested;

    /// <summary>Raised on Up-arrow in an empty composer; the host may call <see cref="BeginEdit"/> with the last own message.</summary>
    public event EventHandler? QuickEditRequested;

    /// <summary>Raised when the VM wants input focus returned to the text box (reply/edit entry, send completion).</summary>
    public event EventHandler? FocusRequested;

    /// <summary>
    /// Host seam: the per-channel scope supplies a factory that produces a fresh
    /// <see cref="EmojiPickerViewModel"/> when <see cref="EmojiPickerRequested"/> fires.
    /// Null → the emoji picker stays inert (headless tests without a provider).
    /// </summary>
    public Func<EmojiPickerViewModel?>? EmojiPickerViewModelFactory { get; set; }

    #endregion

    #region Commands

    [RelayCommand(CanExecute = nameof(CanSendMessage))]
    private async Task SendMessageAsync()
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid)
        {
            _logger.LogWarning("Cannot send message: no active persona.");
            return;
        }

        var text = ComposerText.Trim();
        if (string.IsNullOrEmpty(text) && ComposerAttachments.Count == 0 && Mode is not ComposerMode.Edit)
        {
            return;
        }

        if (text.Length > ChatMessage.MaxContentLength)
        {
            _toastService.Show($"Message exceeds the {ChatMessage.MaxContentLength:N0}-character limit", ToastKind.Warning);
            return;
        }

        IsSending = true;
        try
        {
            var mode = Mode;
            var isEdit = mode is ComposerMode.Edit;

            IReadOnlyList<MediaAttachmentDto>? attachments = null;
            if (!isEdit && ComposerAttachments.Count > 0)
            {
                var sources = ComposerAttachments.Select(a => a.Source).ToList();
                var batch = await OffUiThread.RunAsync(
                        t => _relayedAttachmentUploads.UploadManyAsync(sources, _channelId, ct: t).AsTask())
                    .ConfigureAwait(true);

                if (!batch.AllSucceeded)
                {
                    var failed = string.Join(", ", batch.Failures.Select(f => f.FileName ?? "attachment"));
                    _toastService.Show($"Attachment upload failed ({failed}) — message not sent", ToastKind.Error);
                    return;
                }

                attachments = batch.Attachments;
            }

            var match = FindConversation();
            var recipientId = match is { Kind: ConversationChannelKind.Direct }
                ? match.PeerOrGroupId
                : (PublicIdentityId?)null;

            bool success;
            DomainError error;
            if (mode is ComposerMode.Edit edit)
            {
                var result = await OffUiThread.RunAsync(
                        t => _chatService.EditMessageAsync(
                            new EditMessageCommand(
                                edit.Target.Id,
                                _channelId,
                                currentPersona.IdentityId,
                                recipientId,
                                DeviceId.Primary,
                                DeliveryRoute.RelayedOneToOne,
                                text), t).AsTask())
                    .ConfigureAwait(true);
                success = result.IsSuccess;
                error = result.Error;
            }
            else
            {
                var replyContext = mode is ComposerMode.Reply reply
                    ? new ReplyContextDto(reply.Target.Id, reply.Target.AuthorId)
                    : null;

                var result = await OffUiThread.RunAsync(
                        t => _chatService.SendMessageAsync(
                            new SendMessageCommand(
                                _channelId,
                                currentPersona.IdentityId,
                                recipientId,
                                DeviceId.Primary,
                                DeliveryRoute.RelayedOneToOne,
                                text,
                                ReplyContext: replyContext,
                                Attachments: attachments), t).AsTask())
                    .ConfigureAwait(true);
                success = result.IsSuccess;
                error = result.Error;
            }

            if (success)
            {
                ComposerText = string.Empty;
                ClearAttachments();
                Mode = ComposerMode.Compose;
                _preEditText = null;
                _draftStateService.ClearDraft(currentPersona.IdentityId, _channelId);
                MessageSent?.Invoke(this, EventArgs.Empty);

                if (_relayStateService.Relays.Any() &&
                    _relayStateService.Relays.All(r => r.Status != RelayConnectionStatus.Connected))
                {
                    _toastService.Show(
                        "No relay connected — message queued and will send when the connection returns",
                        ToastKind.Warning);
                }

                FocusRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                _logger.LogWarning("Failed to send message: {Error}", error.Description);
                _toastService.Show("Message could not be sent", ToastKind.Error);
            }
        }
        finally
        {
            IsSending = false;
        }
    }

    /// <summary>Opens the multi-file picker and stages each selection as a relayed attachment chip.</summary>
    [RelayCommand(CanExecute = nameof(IsInputEnabled))]
    private async Task AttachFilesAsync()
    {
        var paths = await _filePickerService
            .PickFilesAsync("Attach files (encrypted via relay)", allowMultiple: true)
            .ConfigureAwait(true);
        if (paths is { Count: > 0 })
        {
            StageFiles(paths);
        }
    }

    /// <summary>Stages local file paths as pending relayed attachments (drag-drop and picker entry point).</summary>
    public void StageFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!IsInputEnabled)
        {
            return;
        }

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            var fileName = Path.GetFileName(path);
            try
            {
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                try
                {
                    if (stream.Length == 0)
                    {
                        _toastService.Show($"{fileName} is empty", ToastKind.Warning);
                        continue;
                    }

                    if (stream.Length > _relayedAttachmentUploads.MaxAttachmentBytes)
                    {
                        _toastService.Show(
                            $"{fileName} exceeds the {_relayedAttachmentUploads.MaxAttachmentBytes / (1024 * 1024)} MB attachment limit — use Direct P2P for large files",
                            ToastKind.Warning);
                        continue;
                    }

                    var contentType = SniffContentType(stream, fileName);
                    ComposerAttachments.Add(new PendingAttachmentModel(
                        new RelayedAttachmentSource(stream, contentType, fileName)));
                    stream = null; // ownership moved to the staged model
                }
                finally
                {
                    stream?.Dispose();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                _logger.LogWarning(ex, "Failed to stage attachment {Path}", path);
                _toastService.Show($"Could not read {fileName}", ToastKind.Error);
            }
        }
    }

    [RelayCommand]
    private void RemoveAttachment(PendingAttachmentModel attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        if (ComposerAttachments.Remove(attachment))
        {
            attachment.Source.ContentStream.Dispose();
        }
    }

    /// <summary>
    /// Direct P2P transfer entry point ("reveals IP" menu item). Honors the persisted
    /// <see cref="P2pDisclosurePromptPolicy"/>: <see cref="P2pDisclosurePromptPolicy.PromptAlways"/>
    /// surfaces the in-composer disclosure banner; <see cref="P2pDisclosurePromptPolicy.ConsentPersisted"/>
    /// skips it (the user previously acknowledged and opted out).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSendFile))]
    private async Task SendFileAsync()
    {
        var policy = await OffUiThread.RunAsync(
                t => _settingsRepository.GetP2pDisclosurePromptPolicyAsync(t))
            .ConfigureAwait(true);

        if (policy == P2pDisclosurePromptPolicy.PromptAlways)
        {
            P2pDisclosurePeerName = FindConversation()?.DisplayName ?? "Peer";
            IsP2pDisclosureBannerVisible = true;
            return;
        }

        await RunP2pTransferAsync().ConfigureAwait(true);
    }

    /// <summary>Acknowledge the P2P IP-disclosure banner and proceed to the file picker.</summary>
    [RelayCommand]
    private async Task ConfirmP2pTransferAsync()
    {
        if (P2pDisclosureOptOut)
        {
            try
            {
                await OffUiThread.RunAsync(
                        t => _settingsRepository.SetP2pDisclosurePromptPolicyAsync(
                            P2pDisclosurePromptPolicy.ConsentPersisted, t))
                    .ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to persist P2P disclosure consent; proceeding anyway.");
            }
        }

        IsP2pDisclosureBannerVisible = false;
        P2pDisclosureOptOut = false;
        await RunP2pTransferAsync().ConfigureAwait(true);
    }

    /// <summary>Cancel the P2P disclosure banner without initiating a transfer.</summary>
    [RelayCommand]
    private void DismissP2pDisclosure()
    {
        IsP2pDisclosureBannerVisible = false;
        P2pDisclosureOptOut = false;
    }

    /// <summary>Dismisses the reply/edit context banner. Edit dismissal restores the pre-edit draft.</summary>
    [RelayCommand]
    private void DismissContextBanner()
    {
        if (Mode is ComposerMode.Edit && _preEditText is not null)
        {
            ComposerText = _preEditText;
            CaretIndex = _preEditCaretIndex;
            _preEditText = null;
        }
        else if (Mode is ComposerMode.Edit)
        {
            ComposerText = string.Empty;
        }

        Mode = ComposerMode.Compose;
        FocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Opens the emoji picker surface via <see cref="EmojiPickerRequested"/> (host-anchored).</summary>
    [RelayCommand]
    private void RequestEmojiPicker() => EmojiPickerRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Banner [Review] affordance; the host navigates to the peer's Contact Info.</summary>
    [RelayCommand]
    private void ReviewSafetyNumber() => ReviewSafetyNumberRequested?.Invoke(this, EventArgs.Empty);

    #endregion

    #region Mode / host entry points

    /// <summary>Enter reply mode targeting <paramref name="target"/> (the snapshot renders the banner read-only).</summary>
    public void BeginReply(ChatMessageSnapshot target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _preEditText = null;
        Mode = new ComposerMode.Reply(target);
        FocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Enter edit mode: the target's content is loaded into the input and the pre-edit draft is stashed for ✕ dismissal.</summary>
    public void BeginEdit(ChatMessageSnapshot target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _preEditText = ComposerText;
        _preEditCaretIndex = CaretIndex;
        Mode = new ComposerMode.Edit(target);
        ComposerText = target.Content;
        CaretIndex = ComposerText.Length;
        FocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Inserts an emoji glyph at the caret and advances the caret past it.</summary>
    public void InsertEmoji(string emoji)
    {
        if (string.IsNullOrEmpty(emoji))
        {
            return;
        }

        var caret = Math.Clamp(CaretIndex, 0, ComposerText.Length);
        ComposerText = ComposerText.Insert(caret, emoji);
        CaretIndex = caret + emoji.Length;
    }

    /// <summary>Up-arrow affordance: asks the host to edit the most recent own message when the composer is empty.</summary>
    public bool RequestQuickEditLastMessage()
    {
        if (!string.IsNullOrEmpty(ComposerText) || QuickEditRequested is null)
        {
            return false;
        }

        QuickEditRequested(this, EventArgs.Empty);
        return true;
    }

    #endregion

    #region Enter behavior

    private async Task LoadEnterBehaviorAsync()
    {
        try
        {
            EnterBehavior = await OffUiThread.RunAsync(
                    t => _settingsRepository.GetComposerEnterBehaviorAsync(t))
                .ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load composer enter behavior; defaulting to SendOnEnter.");
        }
    }

    /// <summary>
    /// Applies the Enter-key decision for the current key press. Returns the decided action
    /// and invokes the send command when the decision is <see cref="ComposerEnterAction.Send"/>.
    /// The tunneling handler uses this to decide whether to mark the press handled.
    /// </summary>
    internal ComposerEnterAction HandleEnterKey(bool isShiftDown, bool isCtrlDown)
    {
        var hasContent = !string.IsNullOrWhiteSpace(ComposerText) || ComposerAttachments.Count > 0;
        var action = ComposerEnterDecider.Decide(
            hasContent, isShiftDown, isCtrlDown, CanSendMessage, EnterBehavior);

        if (action == ComposerEnterAction.Send && SendMessageCommand.CanExecute(null))
        {
            _ = SendMessageCommand.ExecuteAsync(null);
        }

        return action;
    }

    #endregion

    #region Internals

    private bool CanSendFile => Gate == ComposerGate.Ready && !IsSending;

    private ConversationSummaryModel? FindConversation() =>
        _conversationStateService.Conversations.FirstOrDefault(c => c.ConversationId == _channelId);

    private void RefreshConversationState()
    {
        var match = FindConversation();
        var newPeerId = match is { Kind: ConversationChannelKind.Direct }
            ? match.PeerOrGroupId
            : (PublicIdentityId?)null;
        if (newPeerId != _remotePeerId)
        {
            _remotePeerId = newPeerId;
            _ = RefreshSafetyNumberStateAsync(CancellationToken.None);
        }

        IsPendingOutbound = match?.IsPendingOutbound == true;
    }

    private async Task RefreshSafetyNumberStateAsync(CancellationToken ct)
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid)
        {
            SafetyNumberNeedsApproval = false;
            return;
        }

        if (_remotePeerId is not { IsValid: true } peer)
        {
            SafetyNumberNeedsApproval = false;
            return;
        }

        try
        {
            var verification = await OffUiThread.RunAsync(
                    t => _peerContactQueryService.GetPeerVerificationAsync(currentPersona.IdentityId, peer, t))
                .ConfigureAwait(true);
            SafetyNumberNeedsApproval = verification.NeedsApproval;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to refresh peer verification state");
        }
    }

    private async Task RunP2pTransferAsync()
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid)
        {
            _logger.LogWarning("Cannot initiate file transfer: no active persona.");
            return;
        }

        var match = FindConversation();
        var selectedFiles = await _filePickerService
            .PickFilesAsync("Select file(s) to transfer", allowMultiple: true)
            .ConfigureAwait(true);
        if (selectedFiles == null || selectedFiles.Count == 0)
        {
            return;
        }

        var firstFile = selectedFiles[0];
        var directory = Path.GetDirectoryName(firstFile);
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        var rootPath = RootDirectoryPath.Parse(directory);
        var relativePaths = selectedFiles
            .Select(f => SanitizedRelativePath.Parse(Path.GetRelativePath(directory, f)))
            .ToList();

        var recipients = match != null && match.PeerOrGroupId.IsValid
            ? new[] { match.PeerOrGroupId }
            : Array.Empty<PublicIdentityId>();

        var bundleName = RootBundleName.Parse(Path.GetFileName(firstFile));

        var result = await OffUiThread.RunAsync(
                t => _fileTransferActionHandler.InitiateTransferAsync(
                    channelId: _channelId,
                    localInitiator: currentPersona.IdentityId,
                    recipients: recipients,
                    sourceRoot: rootPath,
                    filePaths: relativePaths,
                    wanPolicy: DirectWanPolicy.ExplicitlyAllowed,
                    customBundleName: bundleName).AsTask())
            .ConfigureAwait(true);

        if (result.IsSuccess)
        {
            TransfersChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            _logger.LogWarning("Failed to initiate transfer: {Error}", result.Error.Description);
            _toastService.Show("Transfer could not be started", ToastKind.Error);
        }
    }

    private void OnAttachmentsChanged(in NotifyCollectionChangedEventArgs<PendingAttachmentModel> e)
    {
        OnPropertyChanged(nameof(HasPendingAttachments));
        OnPropertyChanged(nameof(CanSendMessage));
        SendMessageCommand.NotifyCanExecuteChanged();
        SaveVolatileDraft();
    }

    partial void OnComposerTextChanged(string value)
    {
        SaveVolatileDraft();
    }

    private void RestoreVolatileDraft()
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid)
        {
            return;
        }

        // GetDraft never returns null — it yields an empty draft model when nothing is saved.
        var draft = _draftStateService.GetDraft(currentPersona.IdentityId, _channelId);
        if (string.IsNullOrEmpty(draft.Text))
        {
            return;
        }

        ComposerText = draft.Text;
        CaretIndex = draft.CursorPosition;
    }

    private void SaveVolatileDraft()
    {
        var currentPersona = _currentPersonaService.CurrentPersona;
        if (currentPersona == null || !currentPersona.IdentityId.IsValid)
        {
            return;
        }

        // Attachment streams are not serializable into a draft; only file names would be
        // restorable, which risks resurrecting stale chips, so drafts persist text only.
        _draftStateService.SaveDraft(
            currentPersona.IdentityId,
            _channelId,
            new ChatDraftModel(ComposerText, CaretIndex, Array.Empty<string>(), ExpireAfterSeconds: null));
    }

    private void ClearAttachments()
    {
        foreach (var attachment in ComposerAttachments)
        {
            attachment.Source.ContentStream.Dispose();
        }

        ComposerAttachments.Clear();
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength), "…");

    /// <summary>Best-effort content-type sniffing: magic bytes first, extension fallback.</summary>
    internal static string SniffContentType(Stream stream, string fileName)
    {
        Span<byte> header = stackalloc byte[12];
        var read = stream.Read(header);
        stream.Position = 0;

        if (read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (read >= 8 && header[..8].SequenceEqual(PngSignature))
        {
            return "image/png";
        }

        if (read >= 6 && header[0] == 'G' && header[1] == 'I' && header[2] == 'F' && header[3] == '8')
        {
            return "image/gif";
        }

        if (read >= 12 && header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F'
            && header[8] == 'W' && header[9] == 'E' && header[10] == 'B' && header[11] == 'P')
        {
            return "image/webp";
        }

        if (read >= 5 && header[0] == '%' && header[1] == 'P' && header[2] == 'D' && header[3] == 'F' && header[4] == '-')
        {
            return "application/pdf";
        }

        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".txt" or ".md" or ".log" => "text/plain",
            ".json" => "application/json",
            ".xml" => "application/xml",
            ".csv" => "text/csv",
            ".zip" => "application/zip",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".ogg" => "audio/ogg",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".pdf" => "application/pdf",
            _ => "application/octet-stream",
        };
    }

    protected override void DisposeCore()
    {
        ComposerAttachments.CollectionChanged -= OnAttachmentsChanged;
        ClearAttachments();
        base.DisposeCore();
    }

    #endregion
}
