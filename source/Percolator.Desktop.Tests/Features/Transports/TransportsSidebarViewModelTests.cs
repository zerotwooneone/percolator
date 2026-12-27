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
    private Mock<ILocalIdentityKeyStore> _identityKeyStoreMock = null!;
    private Mock<IRelayDirectory> _relayDirectoryMock = null!;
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
        _identityKeyStoreMock = new Mock<ILocalIdentityKeyStore>();
        _relayDirectoryMock = new Mock<IRelayDirectory>();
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
            _identityKeyStoreMock.Object,
            _relayDirectoryMock.Object, _relayDeletionWorkflowMock.Object);
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var logger = NullLogger<TransportsSidebarViewModel>.Instance;

        Action act1 = () => new TransportsSidebarViewModel(null!, _relayStateServiceMock.Object, _fakeInboundService, _currentPersonaServiceMock.Object, _windowManagerMock.Object, logger, _identityKeyStoreMock.Object, _relayDirectoryMock.Object, _relayDeletionWorkflowMock.Object);
        Action act2 = () => new TransportsSidebarViewModel(_navigationService, null!, _fakeInboundService, _currentPersonaServiceMock.Object, _windowManagerMock.Object, logger, _identityKeyStoreMock.Object, _relayDirectoryMock.Object, _relayDeletionWorkflowMock.Object);
        Action act3 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, null!, _currentPersonaServiceMock.Object, _windowManagerMock.Object, logger, _identityKeyStoreMock.Object, _relayDirectoryMock.Object, _relayDeletionWorkflowMock.Object);
        Action act4 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, _fakeInboundService, null!, _windowManagerMock.Object, logger, _identityKeyStoreMock.Object, _relayDirectoryMock.Object, _relayDeletionWorkflowMock.Object);
        Action act5 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, _fakeInboundService, _currentPersonaServiceMock.Object, null!, logger, _identityKeyStoreMock.Object, _relayDirectoryMock.Object, _relayDeletionWorkflowMock.Object);
        Action act6 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, _fakeInboundService, _currentPersonaServiceMock.Object, _windowManagerMock.Object, null!, _identityKeyStoreMock.Object, _relayDirectoryMock.Object, _relayDeletionWorkflowMock.Object);
        Action act7 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, _fakeInboundService, _currentPersonaServiceMock.Object, _windowManagerMock.Object, logger, null!, _relayDirectoryMock.Object, _relayDeletionWorkflowMock.Object);
        Action act8 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, _fakeInboundService, _currentPersonaServiceMock.Object, _windowManagerMock.Object, logger, _identityKeyStoreMock.Object, null!, _relayDeletionWorkflowMock.Object);
        Action act9 = () => new TransportsSidebarViewModel(_navigationService, _relayStateServiceMock.Object, _fakeInboundService, _currentPersonaServiceMock.Object, _windowManagerMock.Object, logger, _identityKeyStoreMock.Object, _relayDirectoryMock.Object, null!);

        act1.Should().Throw<ArgumentNullException>();
        act2.Should().Throw<ArgumentNullException>();
        act3.Should().Throw<ArgumentNullException>();
        act4.Should().Throw<ArgumentNullException>();
        act5.Should().Throw<ArgumentNullException>();
        act6.Should().Throw<ArgumentNullException>();
        act7.Should().Throw<ArgumentNullException>();
        act8.Should().Throw<ArgumentNullException>();
        act9.Should().Throw<ArgumentNullException>();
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
            .Setup(w => w.ShowDialogAsync<AddConnectionDialogViewModel, PublicIdentityId, AddConnectionDialogResult>(
                _personaId, null))
            .ReturnsAsync(new AddConnectionDialogResult(OutboundConnectionStatus.RelayAdded, RelayEndpoint: "percolator://relay.org"));

        await vm.OpenAddConnectionCommand.ExecuteAsync(null);

        _relayStateServiceMock.Verify(
            r => r.LoadRelaysForPersonaAsync(_personaId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task OpenPendingRequestsCommand_OpensDialogViaWindowManager()
    {
        using var vm = CreateViewModel();
        PublicIdentityId dialogPersonaId = default;

        _windowManagerMock
            .Setup(w => w.ShowDialogAsync<PendingRequestsPanelViewModel, PublicIdentityId>(
                _personaId, null))
            .Callback<PublicIdentityId, Avalonia.Controls.Window?>((id, _) => dialogPersonaId = id)
            .Returns(Task.CompletedTask);

        await vm.OpenPendingRequestsCommand.ExecuteAsync(null);

        dialogPersonaId.Should().Be(_personaId);
    }

    [Test]
    public async Task OpenShareInvitationCommand_OpensDialogWithIdentityKeyAndLinkedRelays()
    {
        using var vm = CreateViewModel();
        ShareInvitationDialogParams? capturedParams = null;

        var identityKey = IdentityKey.FromBytes(Enumerable.Repeat((byte)0x07, 32).ToArray());
        _identityKeyStoreMock
            .Setup(k => k.GetIdentityPublicKeyAsync(_personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(identityKey);

        var linkedRelay = RelayEndpoint.Parse("127.0.0.1:5100");
        var unlinkedRelay = RelayEndpoint.Parse("127.0.0.1:5200");
        var signingKey = IdentityKey.FromBytes(Enumerable.Repeat((byte)0x09, 32).ToArray());
        _relayDirectoryMock
            .Setup(d => d.ListAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<RelayDirectoryEntry>
            {
                new(PublicIdentityId.New(), "Linked Hub", linkedRelay, false,
                    new List<PublicIdentityId> { _personaId }, RelaySigningPublicKey: signingKey),
                new(PublicIdentityId.New(), "Unlinked Hub", unlinkedRelay, false,
                    new List<PublicIdentityId>())
            });

        _windowManagerMock
            .Setup(w => w.ShowDialogAsync<ShareInvitationDialogViewModel, ShareInvitationDialogParams>(
                It.IsAny<ShareInvitationDialogParams>(), null))
            .Callback<ShareInvitationDialogParams, Avalonia.Controls.Window?>((p, _) => capturedParams = p)
            .Returns(Task.CompletedTask);

        await vm.OpenShareInvitationCommand.ExecuteAsync(null);

        capturedParams.Should().NotBeNull();
        capturedParams!.IdentityId.Should().Be(_personaId);
        capturedParams.IdentityKey.Should().Be(identityKey);
        capturedParams.RelayEndpoint.Should().Be(linkedRelay);
        capturedParams.AvailableRelays.Should().ContainSingle().Which.Should().Be(linkedRelay);
        capturedParams.RelaySigningKeys.Should().ContainKey(linkedRelay).WhoseValue.Should().Be(signingKey);
    }
}
