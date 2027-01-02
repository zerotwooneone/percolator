// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Shell;

using System;
using System.Collections.Generic;
using System.Threading;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using ObservableCollections;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Shell.ViewModels;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Desktop.Tests.Features.Chats;
using Percolator.Desktop.Features.Inspector.Services;
using Percolator.Desktop.Features.Inspector.ViewModels;
using Percolator.Desktop.Tests.Features.Transports;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using R3;

[TestFixture]
public sealed class MainWindowViewModelTests
{
    private ShellNavigationStateService _navigationService = null!;
    private Mock<ICurrentPersonaService> _currentPersonaServiceMock = null!;
    private Mock<ISessionScopeFactory> _sessionScopeFactoryMock = null!;
    private Mock<IWindowManager> _windowManagerMock = null!;
    private Mock<IRelayStateService> _relayStateServiceMock = null!;
    private Mock<Percolator.Desktop.Features.Shell.Services.IShareInvitationLauncher> _shareInvitationLauncherMock = null!;
    private Mock<Percolator.Application.Delivery.IRelayDeletionWorkflow> _relayDeletionWorkflowMock = null!;
    private Mock<IDialogService> _dialogServiceMock = null!;
    private Mock<Percolator.Application.Connections.IPeerDeletionWorkflow> _peerDeletionWorkflowMock = null!;
    private FakeInboundRequestStateService _fakeInboundService = null!;
    private FakeConversationStateService _fakeConversationService = null!;
    private TransportsSidebarViewModel _transportsSidebar = null!;
    private ProfileInspectorViewModel _inspector = null!;
    private ChatsSidebarViewModel _chatsSidebar = null!;
    private PendingRequestsPanelViewModel _pendingRequests = null!;
    private AccountPopoverViewModel _accountPopover = null!;
    private Subject<ActivePersonaModel?> _currentPersonaChanged = null!;
    private PublicIdentityId _activePersonaId;
    private ActivePersonaModel _testPersonaModel = null!;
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

        _navigationService = new ShellNavigationStateService(new Percolator.Infrastructure.Events.InMemoryEventBus(NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance), NullLogger<ShellNavigationStateService>.Instance);
        _currentPersonaServiceMock = new Mock<ICurrentPersonaService>();
        _sessionScopeFactoryMock = new Mock<ISessionScopeFactory>();
        _windowManagerMock = new Mock<IWindowManager>();
        _relayStateServiceMock = new Mock<IRelayStateService>();
        _shareInvitationLauncherMock = new Mock<Percolator.Desktop.Features.Shell.Services.IShareInvitationLauncher>();
        _relayDeletionWorkflowMock = new Mock<Percolator.Application.Delivery.IRelayDeletionWorkflow>();
        _dialogServiceMock = new Mock<IDialogService>();
        _peerDeletionWorkflowMock = new Mock<Percolator.Application.Connections.IPeerDeletionWorkflow>();
        _fakeInboundService = new FakeInboundRequestStateService();
        _fakeConversationService = new FakeConversationStateService();
        _currentPersonaChanged = new Subject<ActivePersonaModel?>();

        _activePersonaId = new PublicIdentityId(Guid.NewGuid());
        _testPersonaModel = new ActivePersonaModel(_activePersonaId, "Alice");

        _currentPersonaServiceMock.Setup(s => s.CurrentPersona).Returns(_testPersonaModel);
        _currentPersonaServiceMock.Setup(s => s.CurrentPersonaChanged).Returns(_currentPersonaChanged);
        _currentPersonaServiceMock.Setup(s => s.ActivePersonas)
            .Returns(new List<ActivePersonaModel> { _testPersonaModel });
        _currentPersonaServiceMock.Setup(s => s.ActivePersonasChanged)
            .Returns(Observable.Never<IReadOnlyList<ActivePersonaModel>>());

        var fakeRelayList = new ObservableList<RelayChannelModel>();
        var fakeRelayView = fakeRelayList.CreateView(r => r);
        _relayStateServiceMock.Setup(r => r.Relays).Returns(fakeRelayView);

        var fakeRailList = new ObservableList<RelayRailItemModel>();
        _relayStateServiceMock.Setup(r => r.RailItems).Returns(fakeRailList.CreateView(r => r));

        var themeCurrent = new ReactiveProperty<Percolator.Desktop.Common.Services.AppTheme>(
            Percolator.Desktop.Common.Services.AppTheme.Dark);
        var themeServiceMock = new Mock<Percolator.Desktop.Common.Services.IThemeService>();
        themeServiceMock.SetupGet(t => t.Current).Returns(themeCurrent);
        _accountPopover = new AccountPopoverViewModel(
            themeServiceMock.Object,
            _currentPersonaServiceMock.Object,
            _shareInvitationLauncherMock.Object,
            _windowManagerMock.Object,
            new Mock<IWindowHandoffCoordinator>().Object,
            _navigationService,
            new Mock<Percolator.Desktop.Common.Services.IToastService>().Object,
            NullLogger<AccountPopoverViewModel>.Instance);

        _transportsSidebar = new TransportsSidebarViewModel(
            _navigationService,
            _relayStateServiceMock.Object,
            _fakeInboundService,
            _currentPersonaServiceMock.Object,
            _windowManagerMock.Object,
            NullLogger<TransportsSidebarViewModel>.Instance,
            _accountPopover,
            _relayDeletionWorkflowMock.Object);

        _chatsSidebar = new ChatsSidebarViewModel(
            _navigationService,
            _fakeConversationService,
            _relayStateServiceMock.Object,
            _currentPersonaServiceMock.Object,
            _windowManagerMock.Object,
            _dialogServiceMock.Object,
            _peerDeletionWorkflowMock.Object,
            new Mock<IInspectorActionService>().Object,
            new Mock<IConversationMuteStateService>().Object,
            new Mock<IConversationPinStateService>().Object,
            TimeProvider.System,
            NullLogger<ChatsSidebarViewModel>.Instance);

        var eventBus = new Percolator.Infrastructure.Events.InMemoryEventBus(
            NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance);
        _inspector = new ProfileInspectorViewModel(
            _navigationService,
            _currentPersonaServiceMock.Object,
            _fakeConversationService,
            _relayStateServiceMock.Object,
            new Mock<Percolator.Application.Ports.IPeerContactQueryService>().Object,
            new Mock<IPersonaAvatarCache>().Object,
            new Mock<Percolator.Apps.Chat.Features.Groups.IGroupMemberQueryService>().Object,
            new Mock<Percolator.Apps.Chat.Features.Groups.IGroupEpochQueryService>().Object,
            new Mock<Percolator.Apps.Chat.Features.Groups.IGroupProfileQueryService>().Object,
            new Mock<IConversationMuteStateService>().Object,
            new Mock<IInspectorActionService>().Object,
            new Mock<IClipboardService>().Object,
            _dialogServiceMock.Object,
            _windowManagerMock.Object,
            new Mock<Percolator.Desktop.Common.Services.IFilePickerService>().Object,
            new Mock<IImageDownscalerService>().Object,
            new Mock<Percolator.Desktop.Common.Services.IToastService>().Object,
            eventBus,
            TimeProvider.System,
            NullLogger<ProfileInspectorViewModel>.Instance);

        _pendingRequests = new PendingRequestsPanelViewModel(
            _fakeInboundService,
            new Mock<Percolator.Desktop.Features.Transports.Services.IPendingRequestActionService>().Object,
            _currentPersonaServiceMock.Object,
            _dialogServiceMock.Object,
            _navigationService,
            TimeProvider.System,
            NullLogger<PendingRequestsPanelViewModel>.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_previousSyncContext);
        _currentPersonaChanged.Dispose();
        _chatsSidebar.Dispose();
        _transportsSidebar.Dispose();
        _inspector.Dispose();
        _pendingRequests.Dispose();
        _accountPopover.Dispose();
        _fakeInboundService.Dispose();
        _fakeConversationService.Dispose();
        _navigationService.Dispose();
    }

    private MainWindowViewModel CreateViewModel()
    {
        return new MainWindowViewModel(
            _currentPersonaServiceMock.Object,
            _navigationService,
            _sessionScopeFactoryMock.Object,
            _transportsSidebar,
            _chatsSidebar,
            _inspector,
            _pendingRequests,
            _windowManagerMock.Object,
            CreateHandoffCoordinatorMock().Object,
            _relayStateServiceMock.Object,
            new Mock<Percolator.Desktop.Features.Shell.Services.IShareInvitationLauncher>().Object,
            NullLogger<MainWindowViewModel>.Instance);
    }

    private static Mock<IWindowHandoffCoordinator> CreateHandoffCoordinatorMock()
    {
        var mock = new Mock<IWindowHandoffCoordinator>();
        mock.Setup(c => c.IsSessionUnlocked).Returns(new ReactiveProperty<bool>(false));
        return mock;
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var handoff = CreateHandoffCoordinatorMock().Object;
        var launcher = new Mock<Percolator.Desktop.Features.Shell.Services.IShareInvitationLauncher>().Object;
        var logger = NullLogger<MainWindowViewModel>.Instance;

        var act1 = () => new MainWindowViewModel(null!, _navigationService, _sessionScopeFactoryMock.Object, _transportsSidebar, _chatsSidebar, _inspector, _pendingRequests, _windowManagerMock.Object, handoff, _relayStateServiceMock.Object, launcher, logger);
        act1.Should().Throw<ArgumentNullException>().WithParameterName("currentPersonaService");

        var act2 = () => new MainWindowViewModel(_currentPersonaServiceMock.Object, null!, _sessionScopeFactoryMock.Object, _transportsSidebar, _chatsSidebar, _inspector, _pendingRequests, _windowManagerMock.Object, handoff, _relayStateServiceMock.Object, launcher, logger);
        act2.Should().Throw<ArgumentNullException>().WithParameterName("navigationService");

        var act3 = () => new MainWindowViewModel(_currentPersonaServiceMock.Object, _navigationService, null!, _transportsSidebar, _chatsSidebar, _inspector, _pendingRequests, _windowManagerMock.Object, handoff, _relayStateServiceMock.Object, launcher, logger);
        act3.Should().Throw<ArgumentNullException>().WithParameterName("sessionScopeFactory");

        var act4 = () => new MainWindowViewModel(_currentPersonaServiceMock.Object, _navigationService, _sessionScopeFactoryMock.Object, null!, _chatsSidebar, _inspector, _pendingRequests, _windowManagerMock.Object, handoff, _relayStateServiceMock.Object, launcher, logger);
        act4.Should().Throw<ArgumentNullException>().WithParameterName("transportsSidebar");

        var act5 = () => new MainWindowViewModel(_currentPersonaServiceMock.Object, _navigationService, _sessionScopeFactoryMock.Object, _transportsSidebar, null!, _inspector, _pendingRequests, _windowManagerMock.Object, handoff, _relayStateServiceMock.Object, launcher, logger);
        act5.Should().Throw<ArgumentNullException>().WithParameterName("chatsSidebar");

        var act6 = () => new MainWindowViewModel(_currentPersonaServiceMock.Object, _navigationService, _sessionScopeFactoryMock.Object, _transportsSidebar, _chatsSidebar, _inspector, _pendingRequests, null!, handoff, _relayStateServiceMock.Object, launcher, logger);
        act6.Should().Throw<ArgumentNullException>().WithParameterName("windowManager");

        var act6b = () => new MainWindowViewModel(_currentPersonaServiceMock.Object, _navigationService, _sessionScopeFactoryMock.Object, _transportsSidebar, _chatsSidebar, _inspector, null!, _windowManagerMock.Object, handoff, _relayStateServiceMock.Object, launcher, logger);
        act6b.Should().Throw<ArgumentNullException>().WithParameterName("pendingRequests");

        var act7 = () => new MainWindowViewModel(_currentPersonaServiceMock.Object, _navigationService, _sessionScopeFactoryMock.Object, _transportsSidebar, _chatsSidebar, _inspector, _pendingRequests, _windowManagerMock.Object, null!, _relayStateServiceMock.Object, launcher, logger);
        act7.Should().Throw<ArgumentNullException>().WithParameterName("handoffCoordinator");

        var act8 = () => new MainWindowViewModel(_currentPersonaServiceMock.Object, _navigationService, _sessionScopeFactoryMock.Object, _transportsSidebar, _chatsSidebar, _inspector, _pendingRequests, _windowManagerMock.Object, handoff, null!, launcher, logger);
        act8.Should().Throw<ArgumentNullException>().WithParameterName("relayStateService");

        var act9 = () => new MainWindowViewModel(_currentPersonaServiceMock.Object, _navigationService, _sessionScopeFactoryMock.Object, _transportsSidebar, _chatsSidebar, _inspector, _pendingRequests, _windowManagerMock.Object, handoff, _relayStateServiceMock.Object, null!, logger);
        act9.Should().Throw<ArgumentNullException>().WithParameterName("shareInvitationLauncher");
    }

    [Test]
    public void Constructor_SeedsCurrentPersonaFromService()
    {
        using var vm = CreateViewModel();

        vm.CurrentPersona.Should().NotBeNull();
        vm.CurrentPersona!.IdentityId.Should().Be(_activePersonaId);
        vm.CurrentPersona.DisplayName.Should().Be("Alice");
        vm.HasCurrentPersona.Should().BeTrue();
    }

    [Test]
    public void CurrentPersonaChanged_UpdatesViewModel()
    {
        using var vm = CreateViewModel();

        var newPersonaId = new PublicIdentityId(Guid.NewGuid());
        var newPersona = new ActivePersonaModel(newPersonaId, "Bob");

        _currentPersonaChanged.OnNext(newPersona);

        vm.CurrentPersona.Should().Be(newPersona);
        vm.HasCurrentPersona.Should().BeTrue();
    }

    [Test]
    public void ToggleInspectorCommand_TogglesIsInspectorOpen()
    {
        using var vm = CreateViewModel();
        vm.IsInspectorOpen.Should().BeFalse();

        vm.ToggleInspectorCommand.Execute(null);
        vm.IsInspectorOpen.Should().BeTrue();

        vm.ToggleInspectorCommand.Execute(null);
        vm.IsInspectorOpen.Should().BeFalse();
    }

    [Test]
    public void ToggleChatsSidebarCommand_TogglesIsChatsSidebarOpen()
    {
        using var vm = CreateViewModel();
        vm.IsChatsSidebarOpen.Should().BeTrue();

        vm.ToggleChatsSidebarCommand.Execute(null);
        vm.IsChatsSidebarOpen.Should().BeFalse();

        vm.ToggleChatsSidebarCommand.Execute(null);
        vm.IsChatsSidebarOpen.Should().BeTrue();
    }

    [Test]
    public void IsChatsSidebarOpen_PaneWrite_PropagatesToService_AndServicePushUpdatesVm()
    {
        using var vm = CreateViewModel();

        // Pane-originated writes (scrim dismiss, narrow-mode collapse, pane drag)
        // must reach the service — the re-entrancy guard only suppresses echoes
        // of service-originated pushes.
        vm.IsChatsSidebarOpen = false;
        _navigationService.IsChatsSidebarOpen.CurrentValue.Should().BeFalse();

        _navigationService.SetChatsSidebarOpen(true);
        vm.IsChatsSidebarOpen.Should().BeTrue();
        _navigationService.IsChatsSidebarOpen.CurrentValue.Should().BeTrue();
    }

    [Test]
    public void SelectedConversationId_WhenNull_CurrentChatIsNull()
    {
        using var vm = CreateViewModel();
        _navigationService.SelectConversation(null);

        vm.CurrentChat.Should().BeNull();
        vm.ActiveConversationTitle.Should().BeEmpty();
    }

    [Test]
    public async Task OpenAddConnectionCommand_ForwardsToTransportsSidebar()
    {
        using var vm = CreateViewModel();

        await vm.OpenAddConnectionCommand.ExecuteAsync(null);

        _windowManagerMock.Verify(
            w => w.ShowDialogAsync<AddConnectionDialogViewModel, AddConnectionDialogParams, AddConnectionDialogResult>(
                It.Is<AddConnectionDialogParams>(d => d.InitialTab == AddConnectionTab.ConnectToPeer), null),
            Times.Once);
    }

    [Test]
    public async Task OpenAddRelayCommand_ForwardsToTransportsSidebar()
    {
        using var vm = CreateViewModel();

        await vm.OpenAddRelayCommand.ExecuteAsync(null);

        _windowManagerMock.Verify(
            w => w.ShowDialogAsync<AddConnectionDialogViewModel, AddConnectionDialogParams, AddConnectionDialogResult>(
                It.Is<AddConnectionDialogParams>(d => d.InitialTab == AddConnectionTab.AddRelay), null),
            Times.Once);
    }

    [Test]
    public void CurrentPersonaChanged_ResetsCurrentChatToNull()
    {
        using var vm = CreateViewModel();

        var newPersona = new ActivePersonaModel(PublicIdentityId.New(), "Charlie");
        _currentPersonaChanged.OnNext(newPersona);

        vm.CurrentChat.Should().BeNull();
        vm.ActiveConversationTitle.Should().BeEmpty();
    }
}

