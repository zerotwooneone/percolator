// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using ObservableCollections;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.FileTransfer.Domain.Common;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.PluginSdk;

[TestFixture]
public sealed class ChatComposerViewModelTests
{
    private ChannelId _channelId;
    private PublicIdentityId _myPersonaId;
    private PublicIdentityId _peerId;
    private Mock<IChatService> _chatServiceMock = null!;
    private FakeConversationStateService _conversationStateService = null!;
    private ChatDraftStateService _draftStateService = null!;
    private Mock<ICurrentPersonaService> _currentPersonaServiceMock = null!;
    private Mock<IRelayedAttachmentUploadService> _uploadsMock = null!;
    private Mock<IFilePickerService> _filePickerMock = null!;
    private Mock<IDesktopSettingsRepository> _settingsMock = null!;
    private Mock<IFileTransferActionHandler> _actionHandlerMock = null!;
    private Mock<IToastService> _toastServiceMock = null!;
    private Mock<IRelayStateService> _relayStateServiceMock = null!;
    private Mock<IPeerContactQueryService> _peerContactQueryMock = null!;
    private Percolator.Infrastructure.Events.InMemoryEventBus _eventBus = null!;
    private ObservableList<RelayChannelModel> _relays = null!;
    private ISynchronizedView<RelayChannelModel, RelayChannelModel> _relaysView = null!;
    private SynchronizationContext? _previousSyncContext;

    private readonly List<string> _tempFiles = new();
    private readonly Dictionary<string, string> _appSettings = new();
    private readonly List<(string Message, ToastKind Kind)> _toasts = new();
    private SendMessageCommand? _capturedSend;
    private EditMessageCommand? _capturedEdit;

    private sealed class ImmediateSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
        public override void Send(SendOrPostCallback d, object? state) => d(state);
    }

    [SetUp]
    public void SetUp()
    {
        _previousSyncContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new ImmediateSynchronizationContext());

        _channelId = ChannelId.New();
        _myPersonaId = PublicIdentityId.New();
        _peerId = PublicIdentityId.New();
        _tempFiles.Clear();
        _appSettings.Clear();
        _toasts.Clear();
        _capturedSend = null;
        _capturedEdit = null;

        _chatServiceMock = new Mock<IChatService>();
        _chatServiceMock
            .Setup(c => c.SendMessageAsync(It.IsAny<SendMessageCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<PayloadId>.Success(PayloadId.New()))
            .Callback<SendMessageCommand, CancellationToken>((cmd, _) => _capturedSend = cmd);
        _chatServiceMock
            .Setup(c => c.EditMessageAsync(It.IsAny<EditMessageCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success())
            .Callback<EditMessageCommand, CancellationToken>((cmd, _) => _capturedEdit = cmd);

        _conversationStateService = new FakeConversationStateService();

        _currentPersonaServiceMock = new Mock<ICurrentPersonaService>();
        _currentPersonaServiceMock.Setup(p => p.CurrentPersona)
            .Returns(new ActivePersonaModel(_myPersonaId, "Alice"));
        _currentPersonaServiceMock.Setup(p => p.CurrentPersonaChanged)
            .Returns(R3.Observable.Empty<ActivePersonaModel?>());

        _eventBus = new Percolator.Infrastructure.Events.InMemoryEventBus(
            NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance);
        _draftStateService = new ChatDraftStateService(
            _currentPersonaServiceMock.Object,
            _eventBus,
            NullLogger<ChatDraftStateService>.Instance);

        _uploadsMock = new Mock<IRelayedAttachmentUploadService>();
        _uploadsMock.SetupGet(u => u.MaxAttachmentBytes).Returns(50L * 1024 * 1024);
        _uploadsMock
            .Setup(u => u.UploadManyAsync(
                It.IsAny<IReadOnlyList<RelayedAttachmentSource>>(),
                It.IsAny<ChannelId>(),
                It.IsAny<IProgress<TransferProgress>>(),
                It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<RelayedAttachmentSource> sources, ChannelId _, IProgress<TransferProgress>? _, CancellationToken _) =>
                ValueTask.FromResult(new RelayedAttachmentBatchResult(
                    sources.Select((s, i) => new RelayedAttachmentOutcome(
                        i,
                        s.FileName,
                        DomainResult<MediaAttachmentDto>.Success(new MediaAttachmentDto(
                            new BlobId($"blob{i}"), s.FileName, s.ContentType, 1, null, null, null, null))))
                        .ToList())));

        _filePickerMock = new Mock<IFilePickerService>();

        _settingsMock = new Mock<IDesktopSettingsRepository>();
        _settingsMock
            .Setup(s => s.GetAppSettingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string key, CancellationToken _) =>
                Task.FromResult(_appSettings.TryGetValue(key, out var v) ? v : (string?)null));
        _settingsMock
            .Setup(s => s.SetAppSettingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .Callback<string, string, CancellationToken>((k, v, _) => _appSettings[k] = v);

        _actionHandlerMock = new Mock<IFileTransferActionHandler>();
        _actionHandlerMock
            .Setup(a => a.InitiateTransferAsync(
                It.IsAny<ChannelId>(),
                It.IsAny<PublicIdentityId>(),
                It.IsAny<IReadOnlyList<PublicIdentityId>>(),
                It.IsAny<RootDirectoryPath>(),
                It.IsAny<IReadOnlyList<SanitizedRelativePath>>(),
                It.IsAny<DirectWanPolicy>(),
                It.IsAny<RootBundleName?>(),
                It.IsAny<SeedRatio?>(),
                It.IsAny<bool>(),
                It.IsAny<IProgress<TransferPreparationProgress>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<TransferSessionId>.Success(TransferSessionId.New()));

        _toastServiceMock = new Mock<IToastService>();
        _toastServiceMock
            .Setup(t => t.Show(It.IsAny<string>(), It.IsAny<ToastKind>()))
            .Callback<string, ToastKind>((m, k) => _toasts.Add((m, k)));

        _relays = new ObservableList<RelayChannelModel>();
        _relaysView = _relays.CreateView(r => r);
        _relayStateServiceMock = new Mock<IRelayStateService>();
        _relayStateServiceMock.Setup(r => r.Relays).Returns(_relaysView);

        _peerContactQueryMock = new Mock<IPeerContactQueryService>();
        _peerContactQueryMock
            .Setup(q => q.GetPeerVerificationAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<PublicIdentityId>(), It.IsAny<CancellationToken>()))
            .Returns((PublicIdentityId _, PublicIdentityId peer, CancellationToken _) =>
                Task.FromResult(new PeerVerificationReadModel(
                    peer, null, IdentityVerificationStatus.Default, false, null, null)));
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_previousSyncContext);
        _conversationStateService.Dispose();
        _draftStateService.Dispose();
        _eventBus.Dispose();
        _relaysView.Dispose();
        foreach (var path in _tempFiles)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup; the OS temp sweeper reclaims leftovers.
            }
        }
    }

    private ChatComposerViewModel CreateViewModel() =>
        new(
            _channelId,
            _chatServiceMock.Object,
            _conversationStateService,
            _draftStateService,
            _currentPersonaServiceMock.Object,
            _uploadsMock.Object,
            _filePickerMock.Object,
            _settingsMock.Object,
            _actionHandlerMock.Object,
            _toastServiceMock.Object,
            _relayStateServiceMock.Object,
            _peerContactQueryMock.Object,
            _eventBus,
            NullLogger<ChatComposerViewModel>.Instance);

    private void RegisterDirectConversation(bool isPendingOutbound = false, string displayName = "Bob")
    {
        _conversationStateService.BackingList.Add(new ConversationSummaryModel(
            conversationId: _channelId,
            peerOrGroupId: _peerId,
            displayName: displayName,
            kind: ConversationChannelKind.Direct,
            routeType: ConversationRouteType.Relayed,
            relayId: null,
            lastMessageSnippet: "…",
            lastActivityUtc: DateTimeOffset.UtcNow,
            unreadCount: 0,
            isPendingOutbound: isPendingOutbound,
            deliveryStatus: isPendingOutbound ? ConversationDeliveryStatus.Pending : ConversationDeliveryStatus.Connected));
    }

    private static ChatMessageSnapshot MakeSnapshot(string content = "original text") =>
        new(
            Id: PayloadId.New(),
            ChannelId: ChannelId.New(),
            AuthorId: PublicIdentityId.New(),
            AuthorDisplayName: "Bob",
            Content: content,
            TimestampUtc: DateTimeOffset.UtcNow,
            IsOutgoing: false,
            DeliveryStatus: MessageDeliveryStatus.Read,
            IsTombstone: false,
            ExpiresAtUtc: null,
            Reactions: new List<ReactionGroupModel>(),
            AttachmentFileNames: new List<string>());

    private string CreateTempFile(string extension, int byteCount)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{extension}");
        File.WriteAllBytes(path, Enumerable.Repeat((byte)0x41, byteCount).ToArray());
        _tempFiles.Add(path);
        return path;
    }

    #region Enter-decision matrix (A5/F3)

    [Test]
    public void EnterDecider_SendOnEnter_WithContent_NoModifiers_Sends()
    {
        ComposerEnterDecider.Decide(
                hasContent: true, isShiftDown: false, isCtrlDown: false,
                canSend: true, ComposerEnterBehavior.SendOnEnter)
            .Should().Be(ComposerEnterAction.Send);
    }

    [Test]
    public void EnterDecider_SendOnEnter_EmptyComposer_IsSuppressed()
    {
        ComposerEnterDecider.Decide(
                hasContent: false, isShiftDown: false, isCtrlDown: false,
                canSend: true, ComposerEnterBehavior.SendOnEnter)
            .Should().Be(ComposerEnterAction.Suppress);
    }

    [Test]
    public void EnterDecider_SendOnEnter_GatedSend_IsSuppressed()
    {
        ComposerEnterDecider.Decide(
                hasContent: true, isShiftDown: false, isCtrlDown: false,
                canSend: false, ComposerEnterBehavior.SendOnEnter)
            .Should().Be(ComposerEnterAction.Suppress);
    }

    [Test]
    public void EnterDecider_ShiftEnter_AlwaysInsertsNewline()
    {
        ComposerEnterDecider.Decide(
                hasContent: true, isShiftDown: true, isCtrlDown: false,
                canSend: true, ComposerEnterBehavior.SendOnEnter)
            .Should().Be(ComposerEnterAction.InsertNewline);
        ComposerEnterDecider.Decide(
                hasContent: false, isShiftDown: true, isCtrlDown: false,
                canSend: false, ComposerEnterBehavior.NewlineOnEnter)
            .Should().Be(ComposerEnterAction.InsertNewline);
    }

    [Test]
    public void EnterDecider_NewlineOnEnter_EnterInsertsNewline_CtrlEnterSends()
    {
        ComposerEnterDecider.Decide(
                hasContent: true, isShiftDown: false, isCtrlDown: false,
                canSend: true, ComposerEnterBehavior.NewlineOnEnter)
            .Should().Be(ComposerEnterAction.InsertNewline);
        ComposerEnterDecider.Decide(
                hasContent: true, isShiftDown: false, isCtrlDown: true,
                canSend: true, ComposerEnterBehavior.NewlineOnEnter)
            .Should().Be(ComposerEnterAction.Send);
    }

    [Test]
    public async Task HandleEnterKey_SendOnEnter_InvokesSendAndClears()
    {
        using var vm = CreateViewModel();
        vm.ComposerText = "hello";

        vm.HandleEnterKey(isShiftDown: false, isCtrlDown: false).Should().Be(ComposerEnterAction.Send);
        await vm.SendMessageCommand.ExecutionTask!; // settle the fire-and-forget command

        vm.ComposerText.Should().BeEmpty();
        _capturedSend.Should().NotBeNull();
        _capturedSend!.Content.Should().Be("hello");
    }

    [Test]
    public void HandleEnterKey_EmptyComposer_SuppressesAndDoesNotSend()
    {
        using var vm = CreateViewModel();

        vm.HandleEnterKey(isShiftDown: false, isCtrlDown: false).Should().Be(ComposerEnterAction.Suppress);
        _capturedSend.Should().BeNull();
    }

    [Test]
    public void HandleEnterKey_NewlineOnEnterMode_EnterInsertsNewline()
    {
        using var vm = CreateViewModel();
        vm.EnterBehavior = ComposerEnterBehavior.NewlineOnEnter;
        vm.ComposerText = "x";

        vm.HandleEnterKey(isShiftDown: false, isCtrlDown: false).Should().Be(ComposerEnterAction.InsertNewline);
        _capturedSend.Should().BeNull();
    }

    #endregion

    #region Length counter (F3)

    [Test]
    public void LengthCounter_BelowEightyPercent_IsHidden()
    {
        using var vm = CreateViewModel();
        vm.ComposerText = new string('a', (int)(ChatMessage.MaxContentLength * 0.79));

        vm.IsCharacterCounterVisible.Should().BeFalse();
        vm.CharacterCounterText.Should().Be("12,640 / 16,000");
    }

    [Test]
    public void LengthCounter_AtEightyPercent_IsVisible()
    {
        using var vm = CreateViewModel();
        vm.ComposerText = new string('a', 12_800);

        vm.IsCharacterCounterVisible.Should().BeTrue();
        vm.IsCounterWarning.Should().BeFalse();
        vm.CharacterCounterText.Should().Be("12,800 / 16,000");
    }

    [Test]
    public void LengthCounter_PastNinetyFivePercent_IsWarning()
    {
        using var vm = CreateViewModel();
        vm.ComposerText = new string('a', 15_200);

        vm.IsCharacterCounterVisible.Should().BeTrue();
        vm.IsCounterWarning.Should().BeTrue();
        vm.IsCounterCritical.Should().BeFalse();
    }

    [Test]
    public void LengthCounter_AtCap_IsCriticalAndBlocksSend()
    {
        using var vm = CreateViewModel();
        // Domain allows exactly MaxContentLength; send is blocked only past the cap.
        vm.ComposerText = new string('a', ChatMessage.MaxContentLength + 1);

        vm.IsCounterCritical.Should().BeTrue();
        vm.CanSendMessage.Should().BeFalse();
        vm.SendMessageCommand.CanExecute(null).Should().BeFalse();
    }

    #endregion

    #region Staged attachments

    [Test]
    public void StageFiles_StagesChip_AndRemoveDisposesStream()
    {
        using var vm = CreateViewModel();
        var path = CreateTempFile(".txt", 16);

        vm.StageFiles(new[] { path });

        vm.ComposerAttachments.Should().ContainSingle();
        var chip = vm.ComposerAttachments[0];
        chip.FileName.Should().Be(Path.GetFileName(path));
        chip.ContentType.Should().Be("text/plain");
        vm.HasPendingAttachments.Should().BeTrue();

        vm.RemoveAttachmentCommand.Execute(chip);

        vm.ComposerAttachments.Should().BeEmpty();
        vm.HasPendingAttachments.Should().BeFalse();
        chip.Source.ContentStream.CanRead.Should().BeFalse();
    }

    [Test]
    public void StageFiles_OversizedFile_IsRejectedWithToast()
    {
        _uploadsMock.SetupGet(u => u.MaxAttachmentBytes).Returns(4);
        using var vm = CreateViewModel();
        var path = CreateTempFile(".bin", 16);

        vm.StageFiles(new[] { path });

        vm.ComposerAttachments.Should().BeEmpty();
        _toasts.Should().Contain(t => t.Kind == ToastKind.Warning && t.Message.Contains("limit"));
    }

    [Test]
    public void StageFiles_PendingGate_RejectsSilently()
    {
        RegisterDirectConversation(isPendingOutbound: true);
        using var vm = CreateViewModel();
        var path = CreateTempFile(".txt", 16);

        vm.StageFiles(new[] { path });

        vm.ComposerAttachments.Should().BeEmpty();
    }

    [Test]
    public async Task SendMessage_WithStagedAttachments_UploadsAndClears()
    {
        using var vm = CreateViewModel();
        var path = CreateTempFile(".txt", 16);
        vm.StageFiles(new[] { path });
        vm.ComposerText = "with file";

        await vm.SendMessageCommand.ExecuteAsync(null);

        _capturedSend.Should().NotBeNull();
        _capturedSend!.Attachments.Should().NotBeNull().And.ContainSingle();
        vm.ComposerAttachments.Should().BeEmpty();
        vm.ComposerText.Should().BeEmpty();
    }

    #endregion

    #region Send / reply / edit modes

    [Test]
    public async Task SendMessage_HappyPath_ClearsComposerFiresEventClearsDraft()
    {
        using var vm = CreateViewModel();
        vm.ComposerText = "hello there";
        var sent = 0;
        vm.MessageSent += (_, _) => sent++;

        await vm.SendMessageCommand.ExecuteAsync(null);

        sent.Should().Be(1);
        vm.ComposerText.Should().BeEmpty();
        vm.Mode.Should().Be(ComposerMode.Compose);
        _capturedSend.Should().NotBeNull();
        _capturedSend!.Content.Should().Be("hello there");
        _draftStateService.GetDraft(_myPersonaId, _channelId).Text.Should().BeEmpty();
    }

    [Test]
    public async Task SendMessage_InReplyMode_SeedsReplyContextAndExitsMode()
    {
        using var vm = CreateViewModel();
        var target = MakeSnapshot("quoted text");
        vm.BeginReply(target);

        vm.ContextBannerText.Should().Be("Replying to Bob");
        vm.ContextBannerDetail.Should().Contain("quoted text");
        vm.IsContextBannerVisible.Should().BeTrue();
        vm.IsContextBannerDismissible.Should().BeTrue();

        vm.ComposerText = "reply body";
        await vm.SendMessageCommand.ExecuteAsync(null);

        _capturedSend.Should().NotBeNull();
        _capturedSend!.ReplyContext.Should().NotBeNull();
        _capturedSend.ReplyContext!.ParentPayloadId.Should().Be(target.Id);
        _capturedSend.ReplyContext.ParentAuthorId.Should().Be(target.AuthorId);
        vm.Mode.Should().Be(ComposerMode.Compose);
    }

    [Test]
    public async Task SendMessage_InEditMode_EditsTargetAndRestoresCompose()
    {
        using var vm = CreateViewModel();
        var target = MakeSnapshot("before");
        vm.ComposerText = "scratch draft";

        vm.BeginEdit(target);
        vm.ContextBannerText.Should().Be("Editing message");
        vm.ComposerText.Should().Be("before");

        vm.ComposerText = "after";
        await vm.SendMessageCommand.ExecuteAsync(null);

        _capturedSend.Should().BeNull();
        _capturedEdit.Should().NotBeNull();
        _capturedEdit!.TargetPayloadId.Should().Be(target.Id);
        _capturedEdit.NewContent.Should().Be("after");
        vm.Mode.Should().Be(ComposerMode.Compose);
        vm.ComposerText.Should().BeEmpty();
    }

    [Test]
    public void DismissContextBanner_InEditMode_RestoresPreEditDraft()
    {
        using var vm = CreateViewModel();
        vm.ComposerText = "pre-edit draft";
        vm.CaretIndex = 5;

        vm.BeginEdit(MakeSnapshot("edit me"));
        vm.ComposerText.Should().Be("edit me");

        vm.DismissContextBannerCommand.Execute(null);

        vm.Mode.Should().Be(ComposerMode.Compose);
        vm.ComposerText.Should().Be("pre-edit draft");
        vm.CaretIndex.Should().Be(5);
        vm.IsContextBannerVisible.Should().BeFalse();
    }

    [Test]
    public void ComposerText_PersistsVolatileDraft()
    {
        using var vm = CreateViewModel();
        vm.ComposerText = "unsent draft text";

        _draftStateService.GetDraft(_myPersonaId, _channelId).Text.Should().Be("unsent draft text");
    }

    #endregion

    #region Gates

    [Test]
    public void PendingAcceptanceGate_DisablesInputAndSend()
    {
        RegisterDirectConversation(isPendingOutbound: true);
        using var vm = CreateViewModel();

        vm.Gate.Should().Be(ComposerGate.PendingAcceptance);
        vm.IsPendingOutbound.Should().BeTrue();
        vm.IsInputEnabled.Should().BeFalse();
        vm.CanSendMessage.Should().BeFalse();
        vm.SendMessageCommand.CanExecute(null).Should().BeFalse();
        vm.IsContextBannerVisible.Should().BeTrue();
        vm.IsContextBannerDismissible.Should().BeFalse();
        vm.ContextBannerText.Should().Be("Waiting for peer to accept…");
    }

    [Test]
    public void SafetyNumberGate_RequiresReviewAndBlocksSend()
    {
        _peerContactQueryMock
            .Setup(q => q.GetPeerVerificationAsync(_myPersonaId, _peerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PeerVerificationReadModel(
                _peerId, null, IdentityVerificationStatus.Default, NeedsApproval: true, null, null));
        RegisterDirectConversation();
        using var vm = CreateViewModel();

        vm.Gate.Should().Be(ComposerGate.SafetyNumberChanged);
        vm.SafetyNumberNeedsApproval.Should().BeTrue();
        vm.IsReviewActionVisible.Should().BeTrue();
        vm.IsContextBannerUrgent.Should().BeTrue();
        vm.ContextBannerText.Should().Contain("Safety number");
        vm.CanSendMessage.Should().BeFalse();
        vm.SendMessageCommand.CanExecute(null).Should().BeFalse();
    }

    [Test]
    public void ReviewSafetyNumberCommand_RaisesHostEvent()
    {
        RegisterDirectConversation();
        using var vm = CreateViewModel();
        var fired = 0;
        vm.ReviewSafetyNumberRequested += (_, _) => fired++;

        vm.ReviewSafetyNumberCommand.Execute(null);

        fired.Should().Be(1);
    }

    #endregion

    #region P2P disclosure consent flow

    [Test]
    public async Task SendFile_PromptAlwaysPolicy_ShowsDisclosureBannerWithoutTransfer()
    {
        RegisterDirectConversation();
        using var vm = CreateViewModel();
        var transfersChanged = 0;
        vm.TransfersChanged += (_, _) => transfersChanged++;

        await vm.SendFileCommand.ExecuteAsync(null);

        vm.IsP2pDisclosureBannerVisible.Should().BeTrue();
        vm.P2pDisclosurePeerName.Should().Be("Bob");
        vm.P2pDisclosureMessage.Should().Contain("IP address");
        transfersChanged.Should().Be(0);
    }

    [Test]
    public async Task ConfirmP2pTransfer_WithOptOut_PersistsConsentAndTransfers()
    {
        RegisterDirectConversation();
        var file = CreateTempFile(".txt", 8);
        _filePickerMock
            .Setup(f => f.PickFilesAsync(It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<string> { file });
        using var vm = CreateViewModel();
        var transfersChanged = 0;
        vm.TransfersChanged += (_, _) => transfersChanged++;

        await vm.SendFileCommand.ExecuteAsync(null);
        vm.IsP2pDisclosureBannerVisible.Should().BeTrue();

        vm.P2pDisclosureOptOut = true;
        await vm.ConfirmP2pTransferCommand.ExecuteAsync(null);

        vm.IsP2pDisclosureBannerVisible.Should().BeFalse();
        _appSettings["chat.p2pDisclosurePrompt"].Should().Be("ConsentPersisted");
        transfersChanged.Should().Be(1);
    }

    [Test]
    public async Task DismissP2pDisclosure_CancelsWithoutTransfer()
    {
        RegisterDirectConversation();
        using var vm = CreateViewModel();
        var transfersChanged = 0;
        vm.TransfersChanged += (_, _) => transfersChanged++;

        await vm.SendFileCommand.ExecuteAsync(null);
        vm.DismissP2pDisclosureCommand.Execute(null);

        vm.IsP2pDisclosureBannerVisible.Should().BeFalse();
        transfersChanged.Should().Be(0);
    }

    [Test]
    public async Task SendFile_PersistedConsent_SkipsBannerAndTransfers()
    {
        _appSettings["chat.p2pDisclosurePrompt"] = "ConsentPersisted";
        RegisterDirectConversation();
        var file = CreateTempFile(".txt", 8);
        _filePickerMock
            .Setup(f => f.PickFilesAsync(It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<string> { file });
        using var vm = CreateViewModel();
        var transfersChanged = 0;
        vm.TransfersChanged += (_, _) => transfersChanged++;

        await vm.SendFileCommand.ExecuteAsync(null);

        vm.IsP2pDisclosureBannerVisible.Should().BeFalse();
        transfersChanged.Should().Be(1);
    }

    #endregion

    #region Emoji / misc seams

    [Test]
    public void InsertEmoji_InsertsAtCaretAndAdvancesCaret()
    {
        using var vm = CreateViewModel();
        vm.ComposerText = "ab";
        vm.CaretIndex = 1;

        vm.InsertEmoji("🎉");

        vm.ComposerText.Should().Be("a🎉b");
        vm.CaretIndex.Should().Be(3); // surrogate pair counts as 2 UTF-16 units
    }

    [Test]
    public void RequestEmojiPickerCommand_RaisesHostEvent()
    {
        using var vm = CreateViewModel();
        var fired = 0;
        vm.EmojiPickerRequested += (_, _) => fired++;

        vm.RequestEmojiPickerCommand.Execute(null);

        fired.Should().Be(1);
    }

    [Test]
    public void RequestQuickEditLastMessage_EmptyComposer_RaisesEvent()
    {
        using var vm = CreateViewModel();
        var fired = 0;
        vm.QuickEditRequested += (_, _) => fired++;

        vm.RequestQuickEditLastMessage().Should().BeTrue();
        fired.Should().Be(1);

        vm.ComposerText = "not empty";
        vm.RequestQuickEditLastMessage().Should().BeFalse();
    }

    [Test]
    public void SniffContentType_DetectsPngMagicBytes()
    {
        using var stream = new MemoryStream(
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00 });

        ChatComposerViewModel.SniffContentType(stream, "pic.bin").Should().Be("image/png");
    }

    [Test]
    public void SniffContentType_FallsBackToExtension()
    {
        using var stream = new MemoryStream(new byte[] { 1, 2, 3, 4 });

        ChatComposerViewModel.SniffContentType(stream, "notes.md").Should().Be("text/plain");
        ChatComposerViewModel.SniffContentType(stream, "data.unknownext").Should().Be("application/octet-stream");
    }

    #endregion
}
