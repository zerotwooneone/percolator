// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Transports;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using ObservableCollections;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using R3;

[TestFixture]
public sealed class TransportsSidebarViewModelTests
{
    private ShellNavigationStateService _navigationService = null!;
    private Mock<IRelayStateService> _relayStateServiceMock = null!;
    private FakeInboundRequestStateService _fakeInboundService = null!;
    private Mock<ICurrentPersonaService> _currentPersonaServiceMock = null!;
    private Mock<IWindowManager> _windowManagerMock = null!;
    private Mock<Percolator.Desktop.Features.Shell.Services.IShareInvitationLauncher> _shareInvitationLauncherMock = null!;
    private Mock<IThemeService> _themeServiceMock = null!;
    private ReactiveProperty<AppTheme> _themeCurrent = null!;
    private AccountPopoverViewModel _accountPopover = null!;
    private Mock<Percolator.Application.Delivery.IRelayDeletionWorkflow> _relayDeletionWorkflowMock = null!;
    private Subject<ActivePersonaModel?> _currentPersonaChanged = null!;
    private PublicIdentityId _personaId;
    private ActivePersonaModel _personaModel = null!;
    private ObservableList<RelayChannelModel> _relayList = null!;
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
        _relayStateServiceMock = new Mock<IRelayStateService>();
        _fakeInboundService = new FakeInboundRequestStateService();
        _currentPersonaServiceMock = new Mock<ICurrentPersonaService>();
        _windowManagerMock = new Mock<IWindowManager>();
        _shareInvitationLauncherMock = new Mock<Percolator.Desktop.Features.Shell.Services.IShareInvitationLauncher>();
        _themeCurrent = new ReactiveProperty<AppTheme>(AppTheme.Dark);
        _themeServiceMock = new Mock<IThemeService>();
        _themeServiceMock.SetupGet(t => t.Current).Returns(_themeCurrent);
        _relayDeletionWorkflowMock = new Mock<Percolator.Application.Delivery.IRelayDeletionWorkflow>();
        _currentPersonaChanged = new Subject<ActivePersonaModel?>();

        _personaId = PublicIdentityId.New();
        _personaModel = new ActivePersonaModel(_personaId, "Alice");

        _currentPersonaServiceMock.SetupGet(c => c.CurrentPersona).Returns(_personaModel);
        _currentPersonaServiceMock.SetupGet(c => c.CurrentPersonaChanged).Returns(_currentPersonaChanged);
        _currentPersonaServiceMock.SetupGet(c => c.ActivePersonas)
            .Returns(new List<ActivePersonaModel> { _personaModel });
        _currentPersonaServiceMock.SetupGet(c => c.ActivePersonasChanged)
            .Returns(Observable.Never<IReadOnlyList<ActivePersonaModel>>());

        _accountPopover = new AccountPopoverViewModel(
            _themeServiceMock.Object,
            _currentPersonaServiceMock.Object,
            _shareInvitationLauncherMock.Object,
            _windowManagerMock.Object,
            new Mock<IWindowHandoffCoordinator>().Object,
            _navigationService,
            new Mock<IToastService>().Object,
            NullLogger<AccountPopoverViewModel>.Instance);

        _relayList = new ObservableList<RelayChannelModel>();
        var relayView = _relayList.CreateView(r => r);
        _relayStateServiceMock.SetupGet(r => r.Relays).Returns(relayView);
        var railList = new ObservableList<RelayRailItemModel>();
        _relayStateServiceMock.SetupGet(r => r.RailItems).Returns(railList.CreateView(r => r));
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_previousSyncContext);
        _accountPopover.Dispose();
        _themeCurrent.Dispose();
        _navigationService.Dispose();
        _fakeInboundService.Dispose();
        _currentPersonaChanged.Dispose();
    }

    private TransportsSidebarViewModel CreateViewModel()
    {
        return new TransportsSidebarViewModel(
            _navigationService,
            _relayStateServiceMock.Object,
            _fakeInboundService,
            _currentPersonaServiceMock.Object,
            _windowManagerMock.Object,
            NullLogger<TransportsSidebarViewModel>.Instance,
            _accountPopover, _relayDeletionWorkflowMock.Object);
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var logger = NullLogger<TransportsSidebarViewModel>.Instance;

        Action act1 = () => new TransportsSidebarViewModel(null!, _relayStateServiceMock.Object, _fakeInboundService, _currentPersonaServiceMock.Object, _windowManagerMock.Object, logger, _accountPopover, _relayDeletionWorkflowMock.Object);
        Action act2 = () => new TransportsSidebarViewModel(_navigationService, null!, _fakeInboundService, _currentPersonaServiceMock.Object, _windowManagerMock.Object, logger, _accountPopover, _relayDeletionWorkflowMock.Object);
        Action act3 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, null!, _currentPersonaServiceMock.Object, _windowManagerMock.Object, logger, _accountPopover, _relayDeletionWorkflowMock.Object);
        Action act4 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, _fakeInboundService, null!, _windowManagerMock.Object, logger, _accountPopover, _relayDeletionWorkflowMock.Object);
        Action act5 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, _fakeInboundService, _currentPersonaServiceMock.Object, null!, logger, _accountPopover, _relayDeletionWorkflowMock.Object);
        Action act6 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, _fakeInboundService, _currentPersonaServiceMock.Object, _windowManagerMock.Object, null!, _accountPopover, _relayDeletionWorkflowMock.Object);
        Action act7 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, _fakeInboundService, _currentPersonaServiceMock.Object, _windowManagerMock.Object, logger, null!, _relayDeletionWorkflowMock.Object);
        Action act8 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, _fakeInboundService, _currentPersonaServiceMock.Object, _windowManagerMock.Object, logger, _accountPopover, null!);

        act1.Should().Throw<ArgumentNullException>();
        act2.Should().Throw<ArgumentNullException>();
        act3.Should().Throw<ArgumentNullException>();
        act4.Should().Throw<ArgumentNullException>();
        act5.Should().Throw<ArgumentNullException>();
        act6.Should().Throw<ArgumentNullException>();
        act7.Should().Throw<ArgumentNullException>();
        act8.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public void InitialState_HasNoLeftRailSelection()
    {
        using var vm = CreateViewModel();

        vm.ActiveTarget.CurrentValue.Should().Be(LeftRailTarget.None);
        vm.SelectedRelay.Should().BeNull();
        vm.HasCurrentPersona.Should().BeTrue();
        vm.HasPendingRequests.Should().BeFalse();
        vm.PendingRequestsCount.Should().Be(0);
    }

    [Test]
    public void SelectRelayCommand_SwitchesActiveLeftRailTargetToRelay()
    {
        var relayId = PublicIdentityId.New();
        var ep = RelayEndpoint.Parse("percolator://relay.net");
        var relayModel = new RelayChannelModel(relayId, "Relay Alpha", ep, RelayConnectionStatus.Connected);
        _relayList.Add(relayModel);

        using var vm = CreateViewModel();

        vm.SelectRelayCommand.Execute(relayId);

        vm.ActiveTarget.CurrentValue.Should().Be(LeftRailTarget.Relay(relayId));
        vm.SelectedRelay.Should().Be(relayModel);
    }

    [Test]
    public void SelectRelayCommand_ReClickingActiveRelay_TogglesChatsSidebar()
    {
        var relayId = PublicIdentityId.New();
        var ep = RelayEndpoint.Parse("percolator://relay.net");
        _relayList.Add(new RelayChannelModel(relayId, "Relay Alpha", ep, RelayConnectionStatus.Connected));

        using var vm = CreateViewModel();
        vm.SelectRelayCommand.Execute(relayId);
        _navigationService.IsChatsSidebarOpen.CurrentValue.Should().BeTrue();

        vm.SelectRelayCommand.Execute(relayId);
        _navigationService.IsChatsSidebarOpen.CurrentValue.Should().BeFalse();
        vm.ActiveTarget.CurrentValue.Should().Be(LeftRailTarget.Relay(relayId));

        vm.SelectRelayCommand.Execute(relayId);
        _navigationService.IsChatsSidebarOpen.CurrentValue.Should().BeTrue();
    }

    [Test]
    public void SelectRelayCommand_SelectingDifferentRelay_ExpandsChatsSidebar()
    {
        var relayA = PublicIdentityId.New();
        var relayB = PublicIdentityId.New();
        _relayList.Add(new RelayChannelModel(relayA, "A", RelayEndpoint.Parse("percolator://a.net"), RelayConnectionStatus.Connected));
        _relayList.Add(new RelayChannelModel(relayB, "B", RelayEndpoint.Parse("percolator://b.net"), RelayConnectionStatus.Connected));

        using var vm = CreateViewModel();
        vm.SelectRelayCommand.Execute(relayA);
        _navigationService.SetChatsSidebarOpen(false);

        vm.SelectRelayCommand.Execute(relayB);

        _navigationService.IsChatsSidebarOpen.CurrentValue.Should().BeTrue();
        vm.ActiveTarget.CurrentValue.Should().Be(LeftRailTarget.Relay(relayB));
    }

    [Test]
    public void ClearingLeftRailSelection_ResetsTargetAndSelectedRelay()
    {
        var relayId = PublicIdentityId.New();
        var ep = RelayEndpoint.Parse("percolator://relay.net");
        var relayModel = new RelayChannelModel(relayId, "Relay Alpha", ep, RelayConnectionStatus.Connected);
        _relayList.Add(relayModel);

        using var vm = CreateViewModel();
        vm.SelectRelayCommand.Execute(relayId);

        _navigationService.ClearLeftRailSelection();

        vm.ActiveTarget.CurrentValue.Should().Be(LeftRailTarget.None);
        vm.SelectedRelay.Should().BeNull();
    }

    [Test]
    public void PendingRequests_IlluminatesIndicatorLight()
    {
        using var vm = CreateViewModel();
        vm.HasPendingRequests.Should().BeFalse();

        _fakeInboundService.BackingList.Add(new InboundPendingRequestModel(
            PublicIdentityId.New(), "Peer Bob", "1234...5678", DateTimeOffset.UtcNow));

        vm.HasPendingRequests.Should().BeTrue();
        vm.PendingRequestsCount.Should().Be(1);

        _fakeInboundService.BackingList.Clear();

        vm.HasPendingRequests.Should().BeFalse();
        vm.PendingRequestsCount.Should().Be(0);
    }

    [Test]
    public async Task OpenAddConnectionCommand_WhenRelayAdded_ReloadsLeftRail()
    {
        using var vm = CreateViewModel();

        _windowManagerMock
            .Setup(w => w.ShowDialogAsync<AddConnectionDialogViewModel, AddConnectionDialogParams, AddConnectionDialogResult>(
                It.Is<AddConnectionDialogParams>(d => d.ActivePersonaId == _personaId), null))
            .ReturnsAsync(new AddConnectionDialogResult(OutboundConnectionStatus.RelayAdded, RelayEndpoint: "percolator://relay.org"));

        await vm.OpenAddConnectionCommand.ExecuteAsync(null);

        _relayStateServiceMock.Verify(
            r => r.LoadRelaysForPersonaAsync(_personaId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public void OpenPendingRequestsCommand_SwitchesMainPaneToPendingRequests()
    {
        using var vm = CreateViewModel();

        vm.OpenPendingRequestsCommand.Execute(null);

        _navigationService.ActiveMainPane.CurrentValue.Should().Be(MainPaneKind.PendingRequests);
        _navigationService.SelectedConversationId.CurrentValue.Should().BeNull();
        _windowManagerMock.Verify(
            w => w.ShowDialogAsync<PendingRequestsPanelViewModel, PublicIdentityId>(
                It.IsAny<PublicIdentityId>(), It.IsAny<Avalonia.Controls.Window?>()),
            Times.Never,
            "pending requests are an in-window pane now, not a dialog");
    }

    [Test]
    public async Task OpenShareInvitationCommand_DelegatesToShareInvitationLauncher()
    {
        using var vm = CreateViewModel();

        await vm.AccountPopover.OpenShareInvitationCommand.ExecuteAsync(null);

        _shareInvitationLauncherMock.Verify(
            l => l.ShowAsync(It.IsAny<CancellationToken>()), Times.Once);
    }
}
