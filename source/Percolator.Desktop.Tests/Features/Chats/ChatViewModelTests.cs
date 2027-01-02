// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using System.Linq;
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
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Desktop.Features.Inspector.Services;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Apps.Chat.Features.Introductions;

[TestFixture]
public sealed class ChatViewModelTests
{
    private ChannelId _channelId;
    private PublicIdentityId _myPersonaId;
    private Mock<IChatService> _chatServiceMock = null!;
    private Mock<IChatMessageQueryService> _queryServiceMock = null!;
    private FakeConversationStateService _conversationStateService = null!;
    private ChatDraftStateService _draftStateService = null!;
    private Mock<ICurrentPersonaService> _currentPersonaServiceMock = null!;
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
    private Mock<IDesktopSettingsRepository> _settingsRepositoryMock = null!;
    private Mock<IInspectorActionService> _inspectorActionsMock = null!;
    private Mock<ILauncherService> _launcherServiceMock = null!;
    private Mock<ITransferDismissalService> _transferDismissalServiceMock = null!;
    private Mock<IRelayedAttachmentUploadService> _relayedUploadMock = null!;
    private Mock<IEmojiCatalogService> _emojiCatalogMock = null!;
    private IServiceProvider _serviceProvider = null!;
    private Percolator.Infrastructure.Events.InMemoryEventBus _eventBus = null!;
    private SynchronizationContext? _previousSyncContext;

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

        _chatServiceMock = new Mock<IChatService>();
        _queryServiceMock = new Mock<IChatMessageQueryService>();
        _conversationStateService = new FakeConversationStateService();
        _currentPersonaServiceMock = new Mock<ICurrentPersonaService>();
        _currentPersonaServiceMock.Setup(p => p.CurrentPersona)
            .Returns(new ActivePersonaModel(_myPersonaId, "Alice"));
        _currentPersonaServiceMock.Setup(p => p.CurrentPersonaChanged)
            .Returns(R3.Observable.Empty<ActivePersonaModel?>());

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

        // Channel-scope stand-in: ActivatorUtilities resolves the composer's
        // dependencies from this provider (mirrors SessionScopeFactory's scope).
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
        services.AddSingleton(_ftQueryServiceMock.Object);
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

        _chatServiceMock.Setup(c => c.SendMessageAsync(It.IsAny<SendMessageCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<PayloadId>.Success(PayloadId.New()));
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_previousSyncContext);
        _conversationStateService.Dispose();
        _draftStateService.Dispose();
        _eventBus.Dispose();
        (_serviceProvider as IDisposable)?.Dispose();
    }

    private ChatViewModel CreateViewModel()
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
            _dialogServiceMock.Object,
            _filePickerMock.Object,
            _introQueryMock.Object,
            _peerProfileActionsMock.Object,
            _avatarCacheMock.Object,
            _navigationServiceMock.Object,
            _peerContactQueryMock.Object,
            _toastServiceMock.Object,
            _relayStateServiceMock.Object,
            new ChatComposerViewModelFactory(_serviceProvider),
            () => _serviceProvider.GetRequiredService<EmojiPickerViewModel>(),
            Mock.Of<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>(),
            Mock.Of<Percolator.PluginSdk.IBlobStorageService>(),
            _clipboardServiceMock.Object,
            _settingsRepositoryMock.Object,
            _inspectorActionsMock.Object,
            _launcherServiceMock.Object,
            _transferDismissalServiceMock.Object,            _eventBus);
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var act1 = () => new ChatViewModel(
            _channelId,
            null!,
            _queryServiceMock.Object,
            _conversationStateService,
            _draftStateService,
            _currentPersonaServiceMock.Object,
            _timeProvider,
            NullLogger<ChatViewModel>.Instance,
            NullLogger<ChatReloadCoordinator>.Instance,
            _actionHandlerMock.Object,
            _ftQueryServiceMock.Object,
            _dialogServiceMock.Object,
            _filePickerMock.Object,
            _introQueryMock.Object,
            _peerProfileActionsMock.Object,
            _avatarCacheMock.Object,
            _navigationServiceMock.Object,
            _peerContactQueryMock.Object,
            _toastServiceMock.Object,
            _relayStateServiceMock.Object,
            new ChatComposerViewModelFactory(_serviceProvider),
            () => _serviceProvider.GetRequiredService<EmojiPickerViewModel>(),
            Mock.Of<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>(),
            Mock.Of<Percolator.PluginSdk.IBlobStorageService>(),
            _clipboardServiceMock.Object,
            _settingsRepositoryMock.Object,
            _inspectorActionsMock.Object,
            _launcherServiceMock.Object,
            _transferDismissalServiceMock.Object,            _eventBus);
        act1.Should().Throw<ArgumentNullException>().WithParameterName("chatService");

        var act2 = () => new ChatViewModel(
            _channelId,
            _chatServiceMock.Object,
            null!,
            _conversationStateService,
            _draftStateService,
            _currentPersonaServiceMock.Object,
            _timeProvider,
            NullLogger<ChatViewModel>.Instance,
            NullLogger<ChatReloadCoordinator>.Instance,
            _actionHandlerMock.Object,
            _ftQueryServiceMock.Object,
            _dialogServiceMock.Object,
            _filePickerMock.Object,
            _introQueryMock.Object,
            _peerProfileActionsMock.Object,
            _avatarCacheMock.Object,
            _navigationServiceMock.Object,
            _peerContactQueryMock.Object,
            _toastServiceMock.Object,
            _relayStateServiceMock.Object,
            new ChatComposerViewModelFactory(_serviceProvider),
            () => _serviceProvider.GetRequiredService<EmojiPickerViewModel>(),
            Mock.Of<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>(),
            Mock.Of<Percolator.PluginSdk.IBlobStorageService>(),
            _clipboardServiceMock.Object,
            _settingsRepositoryMock.Object,
            _inspectorActionsMock.Object,
            _launcherServiceMock.Object,
            _transferDismissalServiceMock.Object,            _eventBus);
        act2.Should().Throw<ArgumentNullException>().WithParameterName("queryService");

        var act3 = () => new ChatViewModel(
            _channelId,
            _chatServiceMock.Object,
            _queryServiceMock.Object,
            _conversationStateService,
            _draftStateService,
            _currentPersonaServiceMock.Object,
            _timeProvider,
            NullLogger<ChatViewModel>.Instance,
            NullLogger<ChatReloadCoordinator>.Instance,
            null!,
            _ftQueryServiceMock.Object,
            _dialogServiceMock.Object,
            _filePickerMock.Object,
            _introQueryMock.Object,
            _peerProfileActionsMock.Object,
            _avatarCacheMock.Object,
            _navigationServiceMock.Object,
            _peerContactQueryMock.Object,
            _toastServiceMock.Object,
            _relayStateServiceMock.Object,
            new ChatComposerViewModelFactory(_serviceProvider),
            () => _serviceProvider.GetRequiredService<EmojiPickerViewModel>(),
            Mock.Of<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>(),
            Mock.Of<Percolator.PluginSdk.IBlobStorageService>(),
            _clipboardServiceMock.Object,
            _settingsRepositoryMock.Object,
            _inspectorActionsMock.Object,
            _launcherServiceMock.Object,
            _transferDismissalServiceMock.Object,            _eventBus);
        act3.Should().Throw<ArgumentNullException>().WithParameterName("fileTransferActionHandler");

        var act4 = () => new ChatViewModel(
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
            null!,
            _dialogServiceMock.Object,
            _filePickerMock.Object,
            _introQueryMock.Object,
            _peerProfileActionsMock.Object,
            _avatarCacheMock.Object,
            _navigationServiceMock.Object,
            _peerContactQueryMock.Object,
            _toastServiceMock.Object,
            _relayStateServiceMock.Object,
            new ChatComposerViewModelFactory(_serviceProvider),
            () => _serviceProvider.GetRequiredService<EmojiPickerViewModel>(),
            Mock.Of<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>(),
            Mock.Of<Percolator.PluginSdk.IBlobStorageService>(),
            _clipboardServiceMock.Object,
            _settingsRepositoryMock.Object,
            _inspectorActionsMock.Object,
            _launcherServiceMock.Object,
            _transferDismissalServiceMock.Object,            _eventBus);
        act4.Should().Throw<ArgumentNullException>().WithParameterName("fileTransferQueryService");

        var act5 = () => new ChatViewModel(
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
            null!,
            _filePickerMock.Object,
            _introQueryMock.Object,
            _peerProfileActionsMock.Object,
            _avatarCacheMock.Object,
            _navigationServiceMock.Object,
            _peerContactQueryMock.Object,
            _toastServiceMock.Object,
            _relayStateServiceMock.Object,
            new ChatComposerViewModelFactory(_serviceProvider),
            () => _serviceProvider.GetRequiredService<EmojiPickerViewModel>(),
            Mock.Of<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>(),
            Mock.Of<Percolator.PluginSdk.IBlobStorageService>(),
            _clipboardServiceMock.Object,
            _settingsRepositoryMock.Object,
            _inspectorActionsMock.Object,
            _launcherServiceMock.Object,
            _transferDismissalServiceMock.Object,            _eventBus);
        act5.Should().Throw<ArgumentNullException>().WithParameterName("dialogService");

        var act6 = () => new ChatViewModel(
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
            _dialogServiceMock.Object,
            null!,
            _introQueryMock.Object,
            _peerProfileActionsMock.Object,
            _avatarCacheMock.Object,
            _navigationServiceMock.Object,
            _peerContactQueryMock.Object,
            _toastServiceMock.Object,
            _relayStateServiceMock.Object,
            new ChatComposerViewModelFactory(_serviceProvider),
            () => _serviceProvider.GetRequiredService<EmojiPickerViewModel>(),
            Mock.Of<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>(),
            Mock.Of<Percolator.PluginSdk.IBlobStorageService>(),
            _clipboardServiceMock.Object,
            _settingsRepositoryMock.Object,
            _inspectorActionsMock.Object,
            _launcherServiceMock.Object,
            _transferDismissalServiceMock.Object,            _eventBus);
        act6.Should().Throw<ArgumentNullException>().WithParameterName("filePickerService");

        var act7 = () => new ChatViewModel(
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
            _dialogServiceMock.Object,
            _filePickerMock.Object,
            null!,
            _peerProfileActionsMock.Object,
            _avatarCacheMock.Object,
            _navigationServiceMock.Object,
            _peerContactQueryMock.Object,
            _toastServiceMock.Object,
            _relayStateServiceMock.Object,
            new ChatComposerViewModelFactory(_serviceProvider),
            () => _serviceProvider.GetRequiredService<EmojiPickerViewModel>(),
            Mock.Of<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>(),
            Mock.Of<Percolator.PluginSdk.IBlobStorageService>(),
            _clipboardServiceMock.Object,
            _settingsRepositoryMock.Object,
            _inspectorActionsMock.Object,
            _launcherServiceMock.Object,
            _transferDismissalServiceMock.Object,            _eventBus);
        act7.Should().Throw<ArgumentNullException>().WithParameterName("introductionQueryService");
    }

    [Test]
    public void Constructor_RestoresVolatileDraft()
    {
        _draftStateService.SaveDraft(_myPersonaId, _channelId, new ChatDraftModel("Unsent text", 4, new[] { "att.png" }));

        using var vm = CreateViewModel();

        // Wave 3: the composer owns the draft — attachment file names and the
        // ephemeral per-message timer are intentionally not restored.
        vm.Composer.ComposerText.Should().Be("Unsent text");
        vm.Composer.CaretIndex.Should().Be(4);
        vm.Composer.ComposerAttachments.Should().BeEmpty();
        vm.ExpiringTimerLabel.Should().Be("Off");
    }

    [Test]
    public void ComposerText_WhenChanged_PersistsToVolatileDraftService()
    {
        using var vm = CreateViewModel();
        vm.Composer.ComposerText = "Typing new message...";

        var draft = _draftStateService.GetDraft(_myPersonaId, _channelId);
        draft.Text.Should().Be("Typing new message...");
    }

    [Test]
    public void DisappearingTimerHeader_ReflectsPersistedChannelTimer()
    {
        // A3: the header indicator reads the persisted channel timer (no local toggle).
        _inspectorActionsMock
            .Setup(a => a.GetDirectChannelTimerAsync(_channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((uint?)3600);
        _conversationStateService.RegisterDirectConversation(PublicIdentityId.New(), "Bob", _channelId);

        using var vm = CreateViewModel();

        vm.IsExpiringMessagesEnabled.Should().BeTrue();
        vm.ExpiringTimerLabel.Should().Be("1h");
    }

    [Test]
    public async Task SendMessageCommand_CallsChatService_AndClearsDraftOnSuccess()
    {
        _conversationStateService.RegisterDirectConversation(PublicIdentityId.New(), "Bob", _channelId);

        using var vm = CreateViewModel();
        vm.Composer.ComposerText = "Hello Bob!";
        vm.Composer.CanSendMessage.Should().BeTrue();

        await vm.Composer.SendMessageCommand.ExecuteAsync(null);

        vm.Composer.ComposerText.Should().BeEmpty();
        var draft = _draftStateService.GetDraft(_myPersonaId, _channelId);
        draft.Text.Should().BeEmpty();

        _chatServiceMock.Verify(c => c.SendMessageAsync(
            It.Is<SendMessageCommand>(cmd => cmd.ChannelId == _channelId && cmd.Content == "Hello Bob!"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task MessageExpiration_RemovesRow_WhenTimeAdvances()
    {
        var now = _timeProvider.GetUtcNow();
        var expiresAtUnixMs = (ulong)now.AddSeconds(30).ToUnixTimeMilliseconds();

        var message = new ChatMessageReadModel(
            PayloadId.New(),
            _channelId,
            PublicIdentityId.New(),
            (ulong)now.ToUnixTimeMilliseconds(),
            "Self-destructing secret",
            Array.Empty<MentionDto>(),
            null,
            null,
            Array.Empty<MediaAttachmentDto>(),
            null,
            IsTombstone: false,
            Array.Empty<ReactionGroupReadModel>(),
            ExpiresAtUnixMs: expiresAtUnixMs);

        _queryServiceMock.Setup(q => q.GetMessagesAsync(
                _channelId,
                It.IsAny<MessagePageCursor?>(),
                It.IsAny<int>(),
                It.IsAny<ulong>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ChatMessageReadModel> { message });

        using var vm = CreateViewModel();
        await Task.Yield(); // Allow initial load to complete

        vm.Messages.Should().ContainSingle();
        var messageVm = vm.Messages.First();
        messageVm.DisplayContent.Should().Be("Self-destructing secret");
        messageVm.IsTombstone.Should().BeFalse();
        messageVm.IsExpired.Should().BeFalse();

        // Advance time past expiration (e.g. 31 seconds)
        _timeProvider.Advance(TimeSpan.FromSeconds(31));

        // Signal-style vanish: the expired row is removed, not tombstoned in place.
        vm.Messages.Should().BeEmpty();
        messageVm.IsExpired.Should().BeTrue();
        messageVm.DisplayContent.Should().Be("This message was deleted");
    }

    [Test]
    public void PendingOutboundConversation_SetsPendingBanner_AndDisablesCanSendMessage()
    {
        var targetPeer = PublicIdentityId.New();
        _conversationStateService.BackingList.Add(new ConversationSummaryModel(
            conversationId: _channelId,
            peerOrGroupId: targetPeer,
            displayName: "Charlie",
            kind: ConversationChannelKind.Direct,
            relayId: null,
            lastMessageSnippet: "Waiting...",
            lastActivityUtc: DateTimeOffset.UtcNow,
            unreadCount: 0,
            isPendingOutbound: true,
            deliveryStatus: ConversationDeliveryStatus.Pending));

        using var vm = CreateViewModel();

        vm.IsPendingOutbound.Should().BeTrue();
        vm.Composer.ComposerText = "Hello?";
        vm.Composer.Gate.Should().Be(ComposerGate.PendingAcceptance);
        vm.Composer.IsInputEnabled.Should().BeFalse();
        vm.Composer.CanSendMessage.Should().BeFalse();
        vm.Composer.SendMessageCommand.CanExecute(null).Should().BeFalse();
    }

    [Test]
    public void InPlaceAvatarMutation_RefreshesHeaderAvatar()
    {
        // Canonical avatar updates mutate the shared ConversationSummaryModel in place
        // (SyncInPlace) — no ObserveChanged fires, so the header must follow the model's
        // own PropertyChanged. Regression: group avatar edits used to leave the header
        // stale until the conversation was reopened.
        var conv = new ConversationSummaryModel(
            conversationId: _channelId,
            peerOrGroupId: PublicIdentityId.New(),
            displayName: "Team",
            kind: ConversationChannelKind.Group,
            relayId: null,
            lastMessageSnippet: "",
            lastActivityUtc: DateTimeOffset.UtcNow);
        _conversationStateService.BackingList.Add(conv);

        using var vm = CreateViewModel();
        vm.ConversationAvatarBytes.Should().BeNull();

        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        conv.AvatarBytes = png;
        vm.ConversationAvatarBytes.Should().Equal(png);

        conv.DisplayName = "Renamed Team";
        vm.ConversationTitle.Should().Be("Renamed Team");
    }

    private ChatMessageReadModel BuildMessage(
        PublicIdentityId authorId, DateTimeOffset timestampUtc, bool isTombstone = false, string content = "hello") =>
        new(
            PayloadId.New(),
            _channelId,
            authorId,
            (ulong)timestampUtc.ToUnixTimeMilliseconds(),
            content,
            Array.Empty<MentionDto>(),
            ReplyContext: null,
            LinkPreview: null,
            Array.Empty<MediaAttachmentDto>(),
            EditedAtUnixMs: null,
            isTombstone,
            Array.Empty<ReactionGroupReadModel>());

    private void SetupMessages(params ChatMessageReadModel[] messages) =>
        _queryServiceMock.Setup(q => q.GetMessagesAsync(
                _channelId,
                It.IsAny<MessagePageCursor?>(),
                It.IsAny<int>(),
                It.IsAny<ulong>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ChatMessageReadModel>(messages));

    [Test]
    public async Task Grouping_ConsecutiveSameAuthorWithinFiveMinutes_HidesSecondHeader()
    {
        var now = _timeProvider.GetUtcNow();
        var peer = PublicIdentityId.New();
        SetupMessages(
            BuildMessage(peer, now),
            BuildMessage(peer, now.AddMinutes(2)));

        using var vm = CreateViewModel();
        await Task.Yield();

        vm.Messages.Should().HaveCount(2);
        vm.Messages.ElementAt(0).ShowAuthorHeader.Should().BeTrue();
        vm.Messages.ElementAt(1).ShowAuthorHeader.Should().BeFalse();
        vm.Messages.ElementAt(1).IsContinuation.Should().BeTrue();
    }

    [Test]
    public async Task Grouping_AuthorChange_ShowsSecondHeader()
    {
        var now = _timeProvider.GetUtcNow();
        SetupMessages(
            BuildMessage(PublicIdentityId.New(), now),
            BuildMessage(PublicIdentityId.New(), now.AddMinutes(1)));

        using var vm = CreateViewModel();
        await Task.Yield();

        vm.Messages.Should().HaveCount(2);
        vm.Messages.ElementAt(1).ShowAuthorHeader.Should().BeTrue();
        vm.Messages.ElementAt(1).IsContinuation.Should().BeFalse();
    }

    [Test]
    public async Task Grouping_GapBeyondFiveMinutes_ShowsSecondHeader()
    {
        var now = _timeProvider.GetUtcNow();
        var peer = PublicIdentityId.New();
        SetupMessages(
            BuildMessage(peer, now),
            BuildMessage(peer, now.AddMinutes(6)));

        using var vm = CreateViewModel();
        await Task.Yield();

        vm.Messages.Should().HaveCount(2);
        vm.Messages.ElementAt(1).ShowAuthorHeader.Should().BeTrue();
    }

    [Test]
    public async Task Grouping_PreviousTombstone_ShowsHeader()
    {
        var now = _timeProvider.GetUtcNow();
        var peer = PublicIdentityId.New();
        SetupMessages(
            BuildMessage(peer, now, isTombstone: true),
            BuildMessage(peer, now.AddMinutes(1)));

        using var vm = CreateViewModel();
        await Task.Yield();

        vm.Messages.Should().HaveCount(2);
        vm.Messages.ElementAt(1).ShowAuthorHeader.Should().BeTrue();
    }

    [Test]
    public async Task Grouping_PreviousExpired_ShowsHeader()
    {
        var now = _timeProvider.GetUtcNow();
        var peer = PublicIdentityId.New();
        var expired = BuildMessage(peer, now) with
        {
            ExpiresAtUnixMs = (ulong)now.AddSeconds(-1).ToUnixTimeMilliseconds(),
        };
        SetupMessages(expired, BuildMessage(peer, now.AddMinutes(1)));

        using var vm = CreateViewModel();
        await Task.Yield();

        vm.Messages.Should().HaveCount(2);
        vm.Messages.ElementAt(0).IsExpired.Should().BeTrue();
        vm.Messages.ElementAt(1).ShowAuthorHeader.Should().BeTrue();
        vm.Messages.ElementAt(1).IsContinuation.Should().BeFalse();
    }

    [Test]
    public async Task Grouping_PreviousMessageTombstonesOnReload_SecondGainsHeader()
    {
        var now = _timeProvider.GetUtcNow();
        var peer = PublicIdentityId.New();
        var first = BuildMessage(peer, now);
        var second = BuildMessage(peer, now.AddMinutes(1));
        SetupMessages(first, second);

        using var vm = CreateViewModel();
        await Task.Yield();
        vm.Messages.ElementAt(1).ShowAuthorHeader.Should().BeFalse();

        SetupMessages(first with { IsTombstone = true }, second);
        vm.TriggerMessageReload();
        _timeProvider.Advance(TimeSpan.FromMilliseconds(60));

        vm.Messages.ElementAt(1).ShowAuthorHeader.Should().BeTrue();
        vm.Messages.ElementAt(1).IsContinuation.Should().BeFalse();
    }
}
