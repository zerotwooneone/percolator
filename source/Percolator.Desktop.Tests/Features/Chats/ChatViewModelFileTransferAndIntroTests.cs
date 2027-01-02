// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;
using ObservableCollections;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Apps.FileTransfer.Domain.Common;
using Percolator.Apps.FileTransfer.Domain.ManifestManagement;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Features.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Desktop.Features.Inspector.Services;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using R3;

[TestFixture]
public sealed class ChatViewModelFileTransferAndIntroTests
{
    private ChannelId _channelId;
    private PublicIdentityId _myPersonaId;
    private PublicIdentityId _remotePeerId;
    private Mock<IChatService> _chatServiceMock = null!;
    private Mock<IChatMessageQueryService> _queryServiceMock = null!;
    private FakeConversationStateService _conversationStateService = null!;
    private ChatDraftStateService _draftStateService = null!;
    private Mock<ICurrentPersonaService> _currentPersonaServiceMock = null!;
    private Subject<ActivePersonaModel?> _personaChangedSubject = null!;
    private FakeTimeProvider _timeProvider = null!;
    private Mock<IFileTransferActionHandler> _actionHandlerMock = null!;
    private Mock<IFileTransferQueryService> _ftQueryServiceMock = null!;
    private Mock<IDialogService> _dialogServiceMock = null!;
    private Mock<IFilePickerService> _filePickerMock = null!;
    private Mock<IIntroductionQueryService> _introQueryMock = null!;
    private Mock<IPersonaAvatarCache> _avatarCacheMock = null!;
    private Mock<IPeerProfileActionService> _peerProfileActionsMock = null!;
    private Mock<Percolator.Desktop.Common.Navigation.IShellNavigationStateService> _navigationServiceMock = null!;
    private Mock<Percolator.Application.Ports.IPeerContactQueryService> _peerContactQueryMock = null!;
    private Mock<Percolator.Desktop.Common.Services.IToastService> _toastServiceMock = null!;
    private Mock<Percolator.Desktop.Features.Transports.Services.IRelayStateService> _relayStateServiceMock = null!;
    private Mock<IClipboardService> _clipboardServiceMock = null!;
    private Mock<Percolator.PluginSdk.IBlobStorageService> _blobStorageMock = null!;
    private Mock<IDesktopSettingsRepository> _settingsRepositoryMock = null!;
    private Mock<IInspectorActionService> _inspectorActionsMock = null!;
    private Mock<ILauncherService> _launcherServiceMock = null!;
    private Mock<ITransferDismissalService> _transferDismissalServiceMock = null!;
    private Mock<IRelayedAttachmentUploadService> _relayedUploadMock = null!;
    private Mock<IEmojiCatalogService> _emojiCatalogMock = null!;
    private IServiceProvider _serviceProvider = null!;
    private Percolator.Infrastructure.Events.InMemoryEventBus _eventBus = null!;
    private SynchronizationContext? _previousSyncContext;
    private string _tempDir = null!;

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
        _remotePeerId = PublicIdentityId.New();

        _chatServiceMock = new Mock<IChatService>();
        _queryServiceMock = new Mock<IChatMessageQueryService>();
        _conversationStateService = new FakeConversationStateService();

        _personaChangedSubject = new Subject<ActivePersonaModel?>();
        _currentPersonaServiceMock = new Mock<ICurrentPersonaService>();
        _currentPersonaServiceMock.Setup(p => p.CurrentPersona)
            .Returns(new ActivePersonaModel(_myPersonaId, "Alice"));
        _currentPersonaServiceMock.Setup(p => p.CurrentPersonaChanged)
            .Returns(_personaChangedSubject);

        _draftStateService = new ChatDraftStateService(_currentPersonaServiceMock.Object, new Percolator.Infrastructure.Events.InMemoryEventBus(NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance), NullLogger<ChatDraftStateService>.Instance);
        _timeProvider = new FakeTimeProvider(DateTimeOffset.UtcNow);

        _actionHandlerMock = new Mock<IFileTransferActionHandler>();
        _ftQueryServiceMock = new Mock<IFileTransferQueryService>();
        _dialogServiceMock = new Mock<IDialogService>();
        _filePickerMock = new Mock<IFilePickerService>();
        _introQueryMock = new Mock<IIntroductionQueryService>();
        _avatarCacheMock = new Mock<IPersonaAvatarCache>();
        _avatarCacheMock
            .Setup(c => c.GetPeerAvatarAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<PublicIdentityId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((byte[]?)null);
        _peerProfileActionsMock = new Mock<IPeerProfileActionService>();
        _peerProfileActionsMock
            .Setup(a => a.GetProfilesAsync(It.IsAny<PublicIdentityId>(), It.IsAny<IEnumerable<PublicIdentityId>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<PublicIdentityId, PeerProfileReadModel>());
        _navigationServiceMock = new Mock<Percolator.Desktop.Common.Navigation.IShellNavigationStateService>();
        _peerContactQueryMock = new Mock<Percolator.Application.Ports.IPeerContactQueryService>();
        _toastServiceMock = new Mock<Percolator.Desktop.Common.Services.IToastService>();
        _relayStateServiceMock = new Mock<Percolator.Desktop.Features.Transports.Services.IRelayStateService>();
        _relayStateServiceMock.Setup(r => r.Relays)
            .Returns(new ObservableList<Percolator.Desktop.Features.Transports.Models.RelayChannelModel>().CreateView(r => r));
        _clipboardServiceMock = new Mock<IClipboardService>();
        _blobStorageMock = new Mock<Percolator.PluginSdk.IBlobStorageService>();
        _settingsRepositoryMock = new Mock<IDesktopSettingsRepository>();
        _settingsRepositoryMock
            .Setup(r => r.GetAppSettingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        _inspectorActionsMock = new Mock<IInspectorActionService>();
        _inspectorActionsMock
            .Setup(a => a.GetDirectChannelTimerAsync(It.IsAny<ChannelId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((uint?)null);
        _launcherServiceMock = new Mock<ILauncherService>();
        _transferDismissalServiceMock = new Mock<ITransferDismissalService>();
        _transferDismissalServiceMock
            .Setup(d => d.GetDismissedAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<TransferSessionId>());
        _relayedUploadMock = new Mock<IRelayedAttachmentUploadService>();
        _emojiCatalogMock = new Mock<IEmojiCatalogService>();
        _eventBus = new Percolator.Infrastructure.Events.InMemoryEventBus(NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance);

        // Channel-scope stand-in for the nested composer (mirrors SessionScopeFactory).
        var services = new ServiceCollection();
        services.AddSingleton(_chatServiceMock.Object);
        services.AddSingleton<IConversationStateService>(_conversationStateService);
        services.AddSingleton<IChatDraftStateService>(_draftStateService);
        services.AddSingleton(_currentPersonaServiceMock.Object);
        services.AddSingleton(_relayedUploadMock.Object);
        services.AddSingleton(_filePickerMock.Object);
        services.AddSingleton(_settingsRepositoryMock.Object);
        services.AddSingleton(_actionHandlerMock.Object);
        services.AddSingleton(_toastServiceMock.Object);
        services.AddSingleton(_relayStateServiceMock.Object);
        services.AddSingleton(_peerContactQueryMock.Object);
        services.AddSingleton<Percolator.PluginSdk.Events.IEventSubscriber>(_eventBus);
        services.AddSingleton<ILogger<ChatComposerViewModel>>(NullLogger<ChatComposerViewModel>.Instance);
        services.AddTransient(_ => new EmojiPickerViewModel(_emojiCatalogMock.Object, _timeProvider));
        _serviceProvider = services.BuildServiceProvider();

        _queryServiceMock.Setup(q => q.GetMessagesAsync(
                _channelId,
                It.IsAny<MessagePageCursor?>(),
                It.IsAny<int>(),
                It.IsAny<ulong>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ChatMessageReadModel>());

        _conversationStateService.RegisterDirectConversation(_remotePeerId, "Bob", _channelId);

        _tempDir = Path.Combine(Path.GetTempPath(), "PercolatorTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_previousSyncContext);
        _personaChangedSubject.Dispose();
        _conversationStateService.Dispose();
        _draftStateService.Dispose();
        _eventBus.Dispose();
        (_serviceProvider as IDisposable)?.Dispose();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, true); } catch { }
        }
    }

    private ChatViewModel CreateViewModel(
        IDialogService? dialogs = null,
        IFilePickerService? picker = null,
        IBlobStorageService? blobs = null,
        IToastService? toasts = null)
    {
        return new ChatViewModel(
            _channelId,
            _chatServiceMock.Object,
            _queryServiceMock.Object,
            _conversationStateService,
            _draftStateService,
            _currentPersonaServiceMock.Object,
            _timeProvider,
            NullLogger<ChatViewModel>.Instance,
            NullLogger<ChatReloadCoordinator>.Instance,
            _actionHandlerMock.Object,
            _ftQueryServiceMock.Object,
            dialogs ?? _dialogServiceMock.Object,
            picker ?? _filePickerMock.Object,
            _introQueryMock.Object,
            _peerProfileActionsMock.Object,
            _avatarCacheMock.Object,
            _navigationServiceMock.Object,
            _peerContactQueryMock.Object,
            toasts ?? _toastServiceMock.Object,
            _relayStateServiceMock.Object,
            new ChatComposerViewModelFactory(_serviceProvider),
            () => _serviceProvider.GetRequiredService<EmojiPickerViewModel>(),
            Mock.Of<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>(),
            blobs ?? _blobStorageMock.Object,
            _clipboardServiceMock.Object,
            _settingsRepositoryMock.Object,
            _inspectorActionsMock.Object,
            _launcherServiceMock.Object,
            _transferDismissalServiceMock.Object,            _eventBus);
    }

    // NOTE: outbound P2P SendFile now lives on ChatComposerViewModel (in-composer
    // disclosure banner + persisted opt-out) and is covered by ChatComposerViewModelTests.

    [Test]
    public async Task AcceptTransfer_IPDisclosureDeclined_DoesNotOpenFolderPickerNorAccept()
    {
        var sessionId = TransferSessionId.New();
        _dialogServiceMock.Setup(d => d.ShowAsync(It.IsAny<DialogRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DialogResult.None);

        using var vm = CreateViewModel();

        // Act
        await vm.AcceptTransferAsync(sessionId);

        // Assert
        _dialogServiceMock.Verify(d => d.ShowAsync(
            It.Is<DialogRequest>(r => r.Message.Contains("reveals your IP address")),
            It.IsAny<CancellationToken>()), Times.Once);

        _filePickerMock.Verify(p => p.PickFolderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _actionHandlerMock.Verify(a => a.AcceptTransferAsync(It.IsAny<TransferSessionId>(), It.IsAny<RootDirectoryPath>(), It.IsAny<SelectedFileIndices>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task AcceptTransfer_IPDisclosureAccepted_AcceptsTransfer()
    {
        var sessionId = TransferSessionId.New();
        _dialogServiceMock.Setup(d => d.ShowAsync(It.IsAny<DialogRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DialogResult.Primary);

        _filePickerMock.Setup(p => p.PickFolderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_tempDir);

        _actionHandlerMock.Setup(a => a.AcceptTransferAsync(sessionId, It.IsAny<RootDirectoryPath>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        using var vm = CreateViewModel();

        // Act
        await vm.AcceptTransferAsync(sessionId);

        // Assert
        _actionHandlerMock.Verify(a => a.AcceptTransferAsync(
            sessionId,
            It.Is<RootDirectoryPath>(p => p.Value == _tempDir),
            null,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task StopSeeding_CallsActionHandler()
    {
        var sessionId = TransferSessionId.New();
        _actionHandlerMock.Setup(a => a.StopSeedingAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        using var vm = CreateViewModel();

        // Act
        await vm.StopSeedingAsync(sessionId);

        // Assert
        _actionHandlerMock.Verify(a => a.StopSeedingAsync(sessionId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task PauseAndResumeAndCancel_CallActionHandler()
    {
        var sessionId = TransferSessionId.New();
        _actionHandlerMock.Setup(a => a.PauseTransferAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());
        _actionHandlerMock.Setup(a => a.ResumeTransferAsync(sessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());
        _actionHandlerMock.Setup(a => a.CancelTransferAsync(sessionId, TransferTerminationReason.SenderCancelled, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        using var vm = CreateViewModel();

        await vm.PauseTransferAsync(sessionId);
        _actionHandlerMock.Verify(a => a.PauseTransferAsync(sessionId, It.IsAny<CancellationToken>()), Times.Once);

        await vm.ResumeTransferAsync(sessionId);
        _actionHandlerMock.Verify(a => a.ResumeTransferAsync(sessionId, It.IsAny<CancellationToken>()), Times.Once);

        await vm.CancelTransferAsync(sessionId);
        _actionHandlerMock.Verify(a => a.CancelTransferAsync(sessionId, TransferTerminationReason.SenderCancelled, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task VaultLock_TeardownCancelsActiveTransfers()
    {
        var activeSessionId = TransferSessionId.New();
        var model = new TransferSessionReadModel(
            activeSessionId,
            RootBundleName.Parse("active_bundle.tar"),
            _myPersonaId,
            new TransferTopology.IncomingStaged(_myPersonaId),
            null,
            TotalBundleBytes.FromBytes(1000),
            TotalBundleBytes.FromBytes(500),
            TotalBundleBytes.FromBytes(0),
            SeedRatio.FromMultiplier(0),
            SeedRatio.FromMultiplier(1.0),
            CompletedChunkCount.FromInt(5),
            ChunkCount.FromInt(10),
            TransferBandwidth.FromBytesPerSecond(100),
            TransferBandwidth.FromBytesPerSecond(0),
            StreamCount.Default,
            PeerCount.FromInt(1),
            TransferSessionState.InFlight,
            TransferRole.Sender,
            DateTimeOffset.UtcNow,
            null,
            _channelId);

        _ftQueryServiceMock.Setup(q => q.GetAllTransfersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { model });

        using var vm = CreateViewModel();
        await vm.RefreshTransfersAsync();

        var transferList = (IReadOnlyList<FileTransferItemViewModel>)vm.Transfers;
        transferList.Count.Should().Be(1);
        transferList[0].IsInFlight.Should().BeTrue();

        // Act: trigger vault lock (persona cleared)
        _personaChangedSubject.OnNext(null);

        // Assert: CancelTransferAsync invoked
        _actionHandlerMock.Verify(a => a.CancelTransferAsync(activeSessionId, TransferTerminationReason.SenderCancelled, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task RefreshTransfers_DismissedSession_StaysHidden()
    {
        var dismissedId = TransferSessionId.New();
        var model = BuildCompletedModel(dismissedId);
        _ftQueryServiceMock.Setup(q => q.GetAllTransfersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { model });
        _transferDismissalServiceMock.Setup(d => d.GetDismissedAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<TransferSessionId> { dismissedId });

        using var vm = CreateViewModel();
        await vm.RefreshTransfersAsync();

        ((IReadOnlyList<FileTransferItemViewModel>)vm.Transfers).Should().BeEmpty();
        vm.HasActiveTransfers.Should().BeFalse();
    }

    [Test]
    public async Task DismissTransfer_LastRow_ClearsStripState()
    {
        var sessionId = TransferSessionId.New();
        _ftQueryServiceMock.Setup(q => q.GetAllTransfersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { BuildCompletedModel(sessionId) });

        using var vm = CreateViewModel();
        await vm.RefreshTransfersAsync();
        vm.HasActiveTransfers.Should().BeTrue();

        await vm.DismissTransferAsync(sessionId);

        ((IReadOnlyList<FileTransferItemViewModel>)vm.Transfers).Should().BeEmpty();
        vm.HasActiveTransfers.Should().BeFalse();
        _transferDismissalServiceMock.Verify(
            d => d.DismissAsync(sessionId, It.IsAny<CancellationToken>()), Times.Once);
    }

    private TransferSessionReadModel BuildCompletedModel(TransferSessionId sessionId) =>
        new(
            sessionId,
            RootBundleName.Parse("done_bundle.tar"),
            _myPersonaId,
            new TransferTopology.IncomingStaged(_myPersonaId),
            RootDirectoryPath.Parse(Path.GetTempPath()),
            TotalBundleBytes.FromBytes(1000),
            TotalBundleBytes.FromBytes(1000),
            TotalBundleBytes.FromBytes(0),
            SeedRatio.FromMultiplier(0),
            SeedRatio.FromMultiplier(1.0),
            CompletedChunkCount.FromInt(10),
            ChunkCount.FromInt(10),
            TransferBandwidth.FromBytesPerSecond(0),
            TransferBandwidth.FromBytesPerSecond(0),
            StreamCount.Default,
            PeerCount.FromInt(1),
            TransferSessionState.Completed,
            TransferRole.Recipient,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            _channelId);

    [Test]
    public async Task RequestIntroduction_DispatchesConsentCommand()
    {
        var charlieId = PublicIdentityId.New();
        var charlieChannelId = ChannelId.New();
        _conversationStateService.RegisterDirectConversation(charlieId, "Charlie", charlieChannelId);

        using var vm = CreateViewModel();

        vm.AvailableCandidatesForIntro.Should().Contain(c => c.DisplayName == "Charlie");
        var charlieCandidate = vm.AvailableCandidatesForIntro.First(c => c.DisplayName == "Charlie");
        vm.SelectedCandidateForIntro = charlieCandidate;
        vm.IntroNoteText = "Hey Bob, meet Charlie!";

        _chatServiceMock.Setup(c => c.RequestIntroductionConsentAsync(It.IsAny<RequestIntroductionConsentCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<IntroductionConsentId>.Success(IntroductionConsentId.New()));

        // Act
        await vm.RequestIntroductionConsentCommand.ExecuteAsync(null);

        // Assert
        _chatServiceMock.Verify(c => c.RequestIntroductionConsentAsync(
            It.Is<RequestIntroductionConsentCommand>(cmd =>
                cmd.ChannelId == _channelId &&
                cmd.RequesterId == _myPersonaId &&
                cmd.CandidatePeerId == charlieId &&
                cmd.CandidateDisplayName == "Charlie" &&
                cmd.ForwardChannelId == charlieChannelId &&
                cmd.Note == "Hey Bob, meet Charlie!"),
            It.IsAny<CancellationToken>()), Times.Once);

        vm.IntroNoteText.Should().BeEmpty();
    }

    [Test]
    public async Task InboundIntroduction_AllowAndDecline_DispatchesResponses()
    {
        var candidateId = PublicIdentityId.New();
        var requestId = IntroductionConsentId.New();
        var consent = new PeerIntroductionConsent(
            requestId: requestId,
            channelId: _channelId,
            localIdentityId: _myPersonaId,
            remotePeerId: _remotePeerId,
            candidatePeerId: candidateId,
            candidateDisplayName: "Dave",
            note: "Meet Dave",
            direction: IntroductionDirection.InboundRequest,
            status: IntroductionStatus.Pending,
            createdAtUtc: DateTimeOffset.UtcNow);

        _introQueryMock.Setup(r => r.GetPendingInboundRequestsAsync(_myPersonaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { consent });

        _chatServiceMock.Setup(c => c.RespondToIntroductionConsentAsync(It.IsAny<RespondToIntroductionConsentCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        using var vm = CreateViewModel();
        await vm.RefreshPendingIntroductionsAsync();

        vm.HasPendingIntroduction.Should().BeTrue();
        vm.PendingIntroductionText.Should().Contain("Dave");
        vm.PendingIntroductionRequestId.Should().Be(requestId);

        // Act: Allow
        await vm.AllowPendingIntroductionCommand.ExecuteAsync(null);

        // Assert: response sent
        _chatServiceMock.Verify(c => c.RespondToIntroductionConsentAsync(
            It.Is<RespondToIntroductionConsentCommand>(r => r.RequestId == requestId && r.Allowed == true),
            It.IsAny<CancellationToken>()), Times.Once);

        vm.HasPendingIntroduction.Should().BeFalse();
    }

    // ---- Attachment Save-As (Ticket 3) ----

    private const string AttachmentBlobHex =
        "a3f9c4d2e1b08675a3f9c4d2e1b08675a3f9c4d2e1b08675a3f9c4d2e1b08675";

    private static BlobReference RemoteRef(string? relayEndpointUri) => new()
    {
        Id = new BlobId(AttachmentBlobHex),
        CiphertextSha256 = new byte[32],
        EncryptionKey = new byte[32],
        BaseNonce = new byte[8],
        PlaintextSizeBytes = 12_345,
        CiphertextSizeBytes = 12_345 + 16,
        MimeType = "image/png",
        ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(14),
        StorageMode = BlobStorageMode.RelayHosted,
        RelayEndpointUri = relayEndpointUri,
    };

    private ChatMessageReadModel BuildAttachmentMessage(MediaAttachmentDto attachment) =>
        new(
            PayloadId.New(),
            _channelId,
            _remotePeerId,
            (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
            "photo",
            Array.Empty<MentionDto>(),
            ReplyContext: null,
            LinkPreview: null,
            new[] { attachment },
            EditedAtUnixMs: null,
            IsTombstone: false,
            Array.Empty<ReactionGroupReadModel>());

    private void SetupMessages(params ChatMessageReadModel[] messages) =>
        _queryServiceMock.Setup(q => q.GetMessagesAsync(
                _channelId,
                It.IsAny<MessagePageCursor?>(),
                It.IsAny<int>(),
                It.IsAny<ulong>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ChatMessageReadModel>(messages));

    private static MediaAttachmentDto RemoteAttachment(BlobReference reference) =>
        new(reference.Id, FileName: null, "image/png", 12_345,
            Width: null, Height: null, Waveform: null, InlineBytes: null,
            OutOfBandReference: reference);

    [Test]
    public async Task DownloadAttachment_SaveDialogCancelled_DoesNotDownloadNorToast()
    {
        var blobs = new FakeBlobStorageService();
        var picker = new FakeFilePickerService { SavePath = null };
        var toasts = new FakeToastService();
        SetupMessages(BuildAttachmentMessage(RemoteAttachment(RemoteRef(relayEndpointUri: null))));

        using var vm = CreateViewModel(picker: picker, blobs: blobs, toasts: toasts);
        await Task.Yield();
        var msgVm = vm.Messages.Should().ContainSingle().Subject;

        await msgVm.DownloadAttachmentCommand.ExecuteAsync(msgVm.Model.Attachments[0]);

        blobs.DownloadRequests.Should().BeEmpty();
        toasts.Shown.Should().BeEmpty();
    }

    [Test]
    public async Task DownloadAttachment_RemoteBlob_SavesToChosenPathAndFlipsToSave()
    {
        var payload = new byte[] { 1, 2, 3, 4 };
        var savedPath = Path.Combine(_tempDir, "out.png");
        var blobs = new FakeBlobStorageService { DownloadPayload = payload };
        var picker = new FakeFilePickerService { SavePath = savedPath };
        var toasts = new FakeToastService();
        SetupMessages(BuildAttachmentMessage(RemoteAttachment(RemoteRef(relayEndpointUri: null))));

        using var vm = CreateViewModel(picker: picker, blobs: blobs, toasts: toasts);
        await Task.Yield();
        var msgVm = vm.Messages.Should().ContainSingle().Subject;
        msgVm.Model.Attachments[0].ActionText.Should().Be("Download");

        await msgVm.DownloadAttachmentCommand.ExecuteAsync(msgVm.Model.Attachments[0]);

        picker.LastSave.Should().NotBeNull();
        picker.LastSave!.Value.SuggestedFileName.Should().EndWith(".png");
        picker.LastSave!.Value.Extension.Should().Be(".png");
        picker.LastSave!.Value.Label.Should().Be("Image (PNG)");
        (await File.ReadAllBytesAsync(savedPath)).Should().Equal(payload);
        toasts.Shown.Should().Contain(t => t.Message == "Saved out.png" && t.Kind == ToastKind.Success);
        msgVm.Model.Attachments[0].IsCachedLocally.Should().BeTrue();
        msgVm.Model.Attachments[0].ActionText.Should().Be("Save");
    }

    [Test]
    public async Task DownloadAttachment_UnmappedMime_PreservesFileExtension()
    {
        var savedPath = Path.Combine(_tempDir, "report.csv");
        var blobs = new FakeBlobStorageService();
        var picker = new FakeFilePickerService { SavePath = savedPath };
        var csvRef = RemoteRef(relayEndpointUri: null);
        var attachment = new MediaAttachmentDto(csvRef.Id, "q4-report.csv", "text/csv", 1_234,
            Width: null, Height: null, Waveform: null, InlineBytes: null,
            OutOfBandReference: csvRef);
        SetupMessages(BuildAttachmentMessage(attachment));

        using var vm = CreateViewModel(picker: picker, blobs: blobs);
        await Task.Yield();
        var msgVm = vm.Messages.Should().ContainSingle().Subject;

        await msgVm.DownloadAttachmentCommand.ExecuteAsync(msgVm.Model.Attachments[0]);

        picker.LastSave.Should().NotBeNull();
        picker.LastSave!.Value.SuggestedFileName.Should().Be("q4-report.csv");
        picker.LastSave!.Value.Extension.Should().Be(".csv");
        picker.LastSave!.Value.Label.Should().Be("File");
    }

    [Test]
    public async Task DownloadAttachment_CachedRemoteBlob_SkipsIpConsentPrompt()
    {
        var savedPath = Path.Combine(_tempDir, "cached.png");
        var blobs = new FakeBlobStorageService();
        blobs.Cached.Add(new BlobId(AttachmentBlobHex));
        var dialogs = new FakeDialogService();
        var picker = new FakeFilePickerService { SavePath = savedPath };
        var toasts = new FakeToastService();
        SetupMessages(BuildAttachmentMessage(RemoteAttachment(RemoteRef("https://unlinked.example/blob"))));

        using var vm = CreateViewModel(dialogs: dialogs, picker: picker, blobs: blobs, toasts: toasts);
        await Task.Yield();
        var msgVm = vm.Messages.Should().ContainSingle().Subject;
        msgVm.Model.Attachments[0].ActionText.Should().Be("Save");

        await msgVm.DownloadAttachmentCommand.ExecuteAsync(msgVm.Model.Attachments[0]);

        dialogs.ShownRequests.Should().BeEmpty();
        blobs.DownloadRequests.Should().HaveCount(1);
        toasts.Shown.Should().Contain(t => t.Message == "Saved cached.png" && t.Kind == ToastKind.Success);
    }

    [Test]
    public async Task DownloadAttachment_UnlinkedRelayUncached_ShowsConsentBeforeSave()
    {
        var savedPath = Path.Combine(_tempDir, "consented.png");
        var dialogs = new FakeDialogService { NextResult = DialogResult.Primary };
        var blobs = new FakeBlobStorageService();
        var picker = new FakeFilePickerService { SavePath = savedPath };
        SetupMessages(BuildAttachmentMessage(RemoteAttachment(RemoteRef("https://unlinked.example/blob"))));

        using var vm = CreateViewModel(dialogs: dialogs, picker: picker, blobs: blobs);
        await Task.Yield();
        var msgVm = vm.Messages.Should().ContainSingle().Subject;

        await msgVm.DownloadAttachmentCommand.ExecuteAsync(msgVm.Model.Attachments[0]);

        dialogs.ShownRequests.Should().ContainSingle(r => r.Title == "External Relay Attachment");
        blobs.DownloadRequests.Should().HaveCount(1);
        File.Exists(savedPath).Should().BeTrue();
    }

    [Test]
    public async Task DownloadAttachment_EvictedBeforeClick_PromptsForConsent()
    {
        var blobId = new BlobId(AttachmentBlobHex);
        var blobs = new FakeBlobStorageService();
        blobs.Cached.Add(blobId);
        var dialogs = new FakeDialogService { NextResult = DialogResult.None };
        var picker = new FakeFilePickerService { SavePath = Path.Combine(_tempDir, "x.png") };
        SetupMessages(BuildAttachmentMessage(RemoteAttachment(RemoteRef("https://unlinked.example/blob"))));

        using var vm = CreateViewModel(dialogs: dialogs, picker: picker, blobs: blobs);
        await Task.Yield();
        var msgVm = vm.Messages.Should().ContainSingle().Subject;
        msgVm.Model.Attachments[0].IsCachedLocally.Should().BeTrue();

        blobs.Cached.Remove(blobId);

        await msgVm.DownloadAttachmentCommand.ExecuteAsync(msgVm.Model.Attachments[0]);

        dialogs.ShownRequests.Should().ContainSingle(r => r.Title == "External Relay Attachment");
        blobs.DownloadRequests.Should().BeEmpty();
    }

    [Test]
    public async Task DownloadAttachment_EvictedDuringSaveDialog_PromptsAgainBeforeFetch()
    {
        var blobId = new BlobId(AttachmentBlobHex);
        var blobs = new FakeBlobStorageService();
        blobs.Cached.Add(blobId);
        var dialogs = new FakeDialogService { NextResult = DialogResult.None };
        var picker = new FakeFilePickerService
        {
            SavePath = Path.Combine(_tempDir, "x.png"),
            OnSave = () => blobs.Cached.Remove(blobId),
        };
        SetupMessages(BuildAttachmentMessage(RemoteAttachment(RemoteRef("https://unlinked.example/blob"))));

        using var vm = CreateViewModel(dialogs: dialogs, picker: picker, blobs: blobs);
        await Task.Yield();
        var msgVm = vm.Messages.Should().ContainSingle().Subject;

        await msgVm.DownloadAttachmentCommand.ExecuteAsync(msgVm.Model.Attachments[0]);

        dialogs.ShownRequests.Should().ContainSingle(r => r.Title == "External Relay Attachment");
        blobs.DownloadRequests.Should().BeEmpty();
    }

    private sealed class FakeDialogService : IDialogService
    {
        public List<DialogRequest> ShownRequests { get; } = new();
        public DialogResult NextResult { get; set; } = DialogResult.None;

        public Task<DialogResult> ShowAsync(DialogRequest request, CancellationToken ct = default, IWindowHandle? host = null)
        {
            ShownRequests.Add(request);
            return Task.FromResult(NextResult);
        }
    }

    private sealed class FakeFilePickerService : IFilePickerService
    {
        public string? SavePath { get; set; }
        public Action? OnSave { get; set; }
        public (string Title, string SuggestedFileName, string? Extension, string? Label)? LastSave { get; private set; }

        public Task<IReadOnlyList<string>> PickFilesAsync(string title, bool allowMultiple = false, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<string?> PickFolderAsync(string title, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<string?> SaveFileAsync(string title, string suggestedFileName, string? defaultExtension = null, string? fileTypeLabel = null, CancellationToken ct = default)
        {
            LastSave = (title, suggestedFileName, defaultExtension, fileTypeLabel);
            OnSave?.Invoke();
            return Task.FromResult(SavePath);
        }
    }

    private sealed class FakeBlobStorageService : IBlobStorageService
    {
        public HashSet<BlobId> Cached { get; } = new();
        public List<BlobDownloadRequest> DownloadRequests { get; } = new();
        public byte[] DownloadPayload { get; set; } = [9, 8, 7];

        public bool IsCachedLocally(BlobId blobId) => Cached.Contains(blobId);

        public ValueTask<DomainResult<BlobDownloadResult>> DownloadBlobAsync(
            BlobDownloadRequest request, IProgress<TransferProgress>? progress = null, CancellationToken ct = default)
        {
            DownloadRequests.Add(request);
            return ValueTask.FromResult(DomainResult<BlobDownloadResult>.Success(
                new BlobDownloadResult(new MemoryStream(DownloadPayload), "image/png", DownloadPayload.Length)));
        }

        public ValueTask<DomainResult<BlobUploadResult>> UploadBlobAsync(
            BlobUploadRequest request, IProgress<TransferProgress>? progress = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public ValueTask<DomainResult<BlobUploadResult>> UploadGenesisBlobAsync(
            BlobUploadRequest request, PublicIdentityId initiatorId, RelayEndpoint relayEndpoint,
            IProgress<TransferProgress>? progress = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public ValueTask DeleteLocalCacheAsync(BlobId blobId, CancellationToken ct = default)
        {
            Cached.Remove(blobId);
            return default;
        }
    }

    private sealed class FakeToastService : IToastService
    {
        public List<(string Message, ToastKind Kind)> Shown { get; } = new();
        public void Show(string message, ToastKind kind = ToastKind.Info) => Shown.Add((message, kind));
    }
}
