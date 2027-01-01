// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ObservableCollections;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using R3;

namespace Percolator.Desktop.Tests.Features.Transports;

[TestFixture]
public sealed class PendingRequestsPanelViewModelTests
{
    private FakeInboundRequestStateService _fakeInboundService = null!;
    private Mock<IPendingRequestActionService> _pendingRequestActionsMock = null!;
    private Mock<ICurrentPersonaService> _currentPersonaServiceMock = null!;
    private Mock<IDialogService> _dialogServiceMock = null!;
    private Mock<IShellNavigationStateService> _navigationStateMock = null!;
    private Subject<ActivePersonaModel?> _currentPersonaChanged = null!;
    private SynchronizationContext? _previousSyncContext;
    private PublicIdentityId _ownerId;
    private PublicIdentityId _requesterId;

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

        _ownerId = PublicIdentityId.New();
        _requesterId = PublicIdentityId.New();
        _fakeInboundService = new FakeInboundRequestStateService();
        _pendingRequestActionsMock = new Mock<IPendingRequestActionService>();
        _pendingRequestActionsMock
            .Setup(a => a.IsRelayLinkedForPersonaAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<RelayEndpoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _pendingRequestActionsMock
            .Setup(a => a.FindDirectChannelForPeerAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<PublicIdentityId>(), It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ConversationSummaryReadModel?)null);
        _currentPersonaChanged = new Subject<ActivePersonaModel?>();
        _currentPersonaServiceMock = new Mock<ICurrentPersonaService>();
        _currentPersonaServiceMock
            .SetupGet(c => c.CurrentPersonaChanged).Returns(_currentPersonaChanged);
        _dialogServiceMock = new Mock<IDialogService>();
        _navigationStateMock = new Mock<IShellNavigationStateService>();
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_previousSyncContext);
        _currentPersonaChanged.Dispose();
        _fakeInboundService.Dispose();
    }

    private PendingRequestsPanelViewModel CreateViewModel(PublicIdentityId? identityId = null)
    {
        _currentPersonaServiceMock
            .SetupGet(c => c.CurrentPersona)
            .Returns(new ActivePersonaModel(identityId ?? _ownerId, "Alice"));

        return new PendingRequestsPanelViewModel(
            _fakeInboundService,
            _pendingRequestActionsMock.Object,
            _currentPersonaServiceMock.Object,
            _dialogServiceMock.Object,
            _navigationStateMock.Object,
            TimeProvider.System,
            NullLogger<PendingRequestsPanelViewModel>.Instance);
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var logger = NullLogger<PendingRequestsPanelViewModel>.Instance;

        Action act0 = () => new PendingRequestsPanelViewModel(null!,
            _pendingRequestActionsMock.Object, _currentPersonaServiceMock.Object, _dialogServiceMock.Object,
            _navigationStateMock.Object, TimeProvider.System, logger);
        Action act1 = () => new PendingRequestsPanelViewModel(_fakeInboundService,
            null!, _currentPersonaServiceMock.Object, _dialogServiceMock.Object,
            _navigationStateMock.Object, TimeProvider.System, logger);
        Action act2 = () => new PendingRequestsPanelViewModel(_fakeInboundService,
            _pendingRequestActionsMock.Object, null!, _dialogServiceMock.Object,
            _navigationStateMock.Object, TimeProvider.System, logger);
        Action act3 = () => new PendingRequestsPanelViewModel(_fakeInboundService,
            _pendingRequestActionsMock.Object, _currentPersonaServiceMock.Object, _dialogServiceMock.Object,
            _navigationStateMock.Object, TimeProvider.System, null!);

        act0.Should().Throw<ArgumentNullException>();
        act1.Should().Throw<ArgumentNullException>();
        act2.Should().Throw<ArgumentNullException>();
        act3.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public async Task LoadRequestsAsync_PopulatesPendingRequests_ReflectedFromStateService()
    {
        var request = new InboundPendingRequestModel(
            _requesterId, "Alice Pending", "abcd...1234", DateTimeOffset.UtcNow);
        _fakeInboundService.BackingList.Add(request);

        using var vm = CreateViewModel();
        await vm.InitializeAsync(_ownerId);

        _fakeInboundService.LoadedPersonas.Should().Contain(_ownerId);
        vm.Requests.Should().ContainSingle();
        vm.Requests.First().RequesterId.Should().Be(_requesterId);
        vm.Requests.First().DisplayName.Should().Be("Alice Pending");
        vm.HasRequests.Should().BeTrue();
        vm.IsEmpty.Should().BeFalse();
        vm.RequestCount.Should().Be(1);
    }

    [Test]
    public async Task LoadRequestsAsync_WhenEmpty_SetsIsEmptyTrueAndHasRequestsFalse()
    {
        using var vm = CreateViewModel();
        await vm.InitializeAsync(_ownerId);

        vm.Requests.Should().BeEmpty();
        vm.HasRequests.Should().BeFalse();
        vm.IsEmpty.Should().BeTrue();
        vm.RequestCount.Should().Be(0);
    }

    [Test]
    public async Task AcceptRequestAsync_DelegatesToStateService_AndSetsStatusMessage()
    {
        var request = new InboundPendingRequestModel(
            _requesterId, "Alice", "abcd...1234", DateTimeOffset.UtcNow);
        _fakeInboundService.BackingList.Add(request);

        using var vm = CreateViewModel();
        await vm.InitializeAsync(_ownerId);

        var item = vm.Requests.Single();
        await vm.AcceptRequestAsync(item);

        _fakeInboundService.Accepted.Should().ContainSingle();
        _fakeInboundService.Accepted[0].Should().Be((_ownerId, _requesterId));

        vm.Requests.Should().BeEmpty();
        vm.HasRequests.Should().BeFalse();
        vm.StatusMessage.Should().Contain("Alice");
        vm.ErrorMessage.Should().BeNull();
    }

    [Test]
    public async Task RejectRequestAsync_DelegatesToStateService_AndSetsStatusMessage()
    {
        var request = new InboundPendingRequestModel(
            _requesterId, "Bob", "abcd...1234", DateTimeOffset.UtcNow);
        _fakeInboundService.BackingList.Add(request);

        using var vm = CreateViewModel();
        await vm.InitializeAsync(_ownerId);

        var item = vm.Requests.Single();
        await vm.RejectRequestAsync(item);

        _fakeInboundService.Rejected.Should().ContainSingle();
        _fakeInboundService.Rejected[0].Should().Be((_ownerId, _requesterId));

        vm.Requests.Should().BeEmpty();
        vm.HasRequests.Should().BeFalse();
        vm.StatusMessage.Should().Contain("Bob");
    }

    [Test]
    public async Task BlockRequestAsync_DelegatesToStateService_AndSetsStatusMessage()
    {
        var request = new InboundPendingRequestModel(
            _requesterId, "Eve Spammer", "abcd...1234", DateTimeOffset.UtcNow);
        _fakeInboundService.BackingList.Add(request);

        using var vm = CreateViewModel();
        await vm.InitializeAsync(_ownerId);

        var item = vm.Requests.Single();
        await vm.BlockRequestAsync(item);

        _fakeInboundService.Blocked.Should().ContainSingle();
        _fakeInboundService.Blocked[0].Should().Be((_ownerId, _requesterId));

        vm.Requests.Should().BeEmpty();
        vm.HasRequests.Should().BeFalse();
        vm.StatusMessage.Should().Contain("Eve Spammer");
        vm.StatusMessage.Should().Contain("Future packets will be silently dropped");
    }

    [Test]
    public async Task AcceptGroupInviteAsync_WhenRelayLinked_DelegatesAndNavigates()
    {
        var relayIdentityId = PublicIdentityId.New();
        var invite = new PendingGroupInviteModel(
            new InvitationId("inv-1"), ChannelId.New(), "Team Alpha",
            _requesterId, "Alice", null,
            "percolator://relay.example.test:5101", relayIdentityId, DateTimeOffset.UtcNow.AddHours(1));
        _fakeInboundService.GroupBackingList.Add(invite);

        _pendingRequestActionsMock
            .Setup(a => a.IsRelayLinkedForPersonaAsync(
                _ownerId, It.IsAny<RelayEndpoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        using var vm = CreateViewModel();
        await vm.InitializeAsync(_ownerId);
        var item = vm.GroupInvites.Single();
        await vm.AcceptGroupInviteAsync(item);

        _dialogServiceMock.Verify(d => d.ShowAsync(It.IsAny<DialogRequest>(), It.IsAny<CancellationToken>()), Times.Never,
            "an already-linked relay must not prompt for consent");
        _fakeInboundService.AcceptedGroupInvites.Should().ContainSingle();
        _fakeInboundService.AcceptedGroupInvites[0].Should().Be((_ownerId, new InvitationId("inv-1")));
        _navigationStateMock.Verify(n => n.NavigateToRelay(relayIdentityId, true), Times.Once);
        _navigationStateMock.Verify(n => n.SelectConversation(_fakeInboundService.AcceptedGroupChannelId), Times.Once);
        vm.StatusMessage.Should().Contain("Team Alpha");
        vm.ErrorMessage.Should().BeNull();
    }

    [Test]
    public async Task AcceptGroupInviteAsync_WhenRelayNotLinked_PromptsConsentAndLinks()
    {
        var relayIdentityId = PublicIdentityId.New();
        var invite = new PendingGroupInviteModel(
            new InvitationId("inv-2"), ChannelId.New(), "Team Beta",
            _requesterId, "Bob", null,
            "percolator://new-relay.example.test:5102", null, DateTimeOffset.UtcNow.AddHours(1));
        _fakeInboundService.GroupBackingList.Add(invite);

        _dialogServiceMock.Setup(d => d.ShowAsync(It.IsAny<DialogRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DialogResult.Primary);
        _pendingRequestActionsMock
            .Setup(a => a.LinkRemoteRelayAsync(
                _ownerId, It.IsAny<RelayEndpoint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<RelayDirectoryEntry>.Success(
                new RelayDirectoryEntry(relayIdentityId, "New Relay", RelayEndpoint.Parse("percolator://new-relay.example.test:5102"), false, new[] { _ownerId })));

        using var vm = CreateViewModel();
        await vm.InitializeAsync(_ownerId);
        var item = vm.GroupInvites.Single();
        await vm.AcceptGroupInviteAsync(item);

        _dialogServiceMock.Verify(d => d.ShowAsync(
            It.Is<DialogRequest>(r => r.Title == "Link Group Relay"), It.IsAny<CancellationToken>()), Times.Once);
        _pendingRequestActionsMock.Verify(a => a.LinkRemoteRelayAsync(
            _ownerId, It.IsAny<RelayEndpoint>(), It.IsAny<CancellationToken>()), Times.Once);
        _fakeInboundService.AcceptedGroupInvites.Should().ContainSingle();
        _navigationStateMock.Verify(n => n.NavigateToRelay(relayIdentityId, true), Times.Once);
    }

    [Test]
    public async Task AcceptGroupInviteAsync_WhenConsentDeclined_DoesNotAccept()
    {
        var invite = new PendingGroupInviteModel(
            new InvitationId("inv-3"), ChannelId.New(), "Team Gamma",
            _requesterId, "Carol", null,
            "percolator://new-relay.example.test:5102", null, DateTimeOffset.UtcNow.AddHours(1));
        _fakeInboundService.GroupBackingList.Add(invite);

        _dialogServiceMock.Setup(d => d.ShowAsync(It.IsAny<DialogRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DialogResult.None);

        using var vm = CreateViewModel();
        await vm.InitializeAsync(_ownerId);
        var item = vm.GroupInvites.Single();
        await vm.AcceptGroupInviteAsync(item);

        _fakeInboundService.AcceptedGroupInvites.Should().BeEmpty();
        _pendingRequestActionsMock.Verify(a => a.LinkRemoteRelayAsync(
            It.IsAny<PublicIdentityId>(), It.IsAny<RelayEndpoint>(), It.IsAny<CancellationToken>()), Times.Never);
        vm.GroupInvites.Should().ContainSingle("the invite stays staged when the user cancels consent");
    }

    [Test]
    public async Task DeclineGroupInviteAsync_DelegatesToStateService()
    {
        var invite = new PendingGroupInviteModel(
            new InvitationId("inv-4"), ChannelId.New(), "Team Delta",
            _requesterId, "Dave", null,
            null, null, DateTimeOffset.UtcNow.AddHours(1));
        _fakeInboundService.GroupBackingList.Add(invite);

        using var vm = CreateViewModel();
        await vm.InitializeAsync(_ownerId);
        var item = vm.GroupInvites.Single();
        await vm.DeclineGroupInviteAsync(item);

        _fakeInboundService.DeclinedGroupInvites.Should().ContainSingle();
        _fakeInboundService.DeclinedGroupInvites[0].Should().Be((_ownerId, new InvitationId("inv-4")));
        vm.GroupInvites.Should().BeEmpty();
        vm.StatusMessage.Should().Contain("Team Delta");
    }
}

internal sealed class FakeInboundRequestStateService : IInboundRequestStateService
{
    private readonly ObservableList<InboundPendingRequestModel> _list = new();
    private readonly ISynchronizedView<InboundPendingRequestModel, InboundPendingRequestModel> _view;
    private readonly ObservableList<PendingGroupInviteModel> _groupList = new();
    private readonly ISynchronizedView<PendingGroupInviteModel, PendingGroupInviteModel> _groupView;
    private readonly ReactiveProperty<int> _count = new(0);
    private int _requestCount;
    private int _groupCount;

    public FakeInboundRequestStateService()
    {
        _view = _list.CreateView(x => x);
        _view.ObserveCountChanged(true).Subscribe(c =>
        {
            _requestCount = c;
            _count.Value = _requestCount + _groupCount;
        });
        _groupView = _groupList.CreateView(x => x);
        _groupView.ObserveCountChanged(true).Subscribe(c =>
        {
            _groupCount = c;
            _count.Value = _requestCount + _groupCount;
        });
    }

    public ReadOnlyReactiveProperty<int> PendingCount => _count;
    public ISynchronizedView<InboundPendingRequestModel, InboundPendingRequestModel> Requests => _view;
    public ISynchronizedView<PendingGroupInviteModel, PendingGroupInviteModel> GroupInvites => _groupView;
    public ObservableList<InboundPendingRequestModel> BackingList => _list;
    public ObservableList<PendingGroupInviteModel> GroupBackingList => _groupList;

    public List<PublicIdentityId> LoadedPersonas { get; } = new();
    public List<(PublicIdentityId Persona, PublicIdentityId Requester)> Accepted { get; } = new();
    public List<(PublicIdentityId Persona, PublicIdentityId Requester)> Rejected { get; } = new();
    public List<(PublicIdentityId Persona, PublicIdentityId Requester)> Blocked { get; } = new();
    public List<(PublicIdentityId Persona, InvitationId Invitation)> AcceptedGroupInvites { get; } = new();
    public List<(PublicIdentityId Persona, InvitationId Invitation)> DeclinedGroupInvites { get; } = new();
    public ChannelId AcceptedGroupChannelId { get; set; } = ChannelId.New();

    public Task LoadRequestsForPersonaAsync(PublicIdentityId personaId, CancellationToken ct = default)
    {
        LoadedPersonas.Add(personaId);
        return Task.CompletedTask;
    }

    public Task AcceptRequestAsync(PublicIdentityId personaId, PublicIdentityId requesterId, CancellationToken ct = default)
    {
        Accepted.Add((personaId, requesterId));
        var item = _list.FirstOrDefault(r => r.RequesterId == requesterId);
        if (item != null) _list.Remove(item);
        return Task.CompletedTask;
    }

    public Task RejectRequestAsync(PublicIdentityId personaId, PublicIdentityId requesterId, CancellationToken ct = default)
    {
        Rejected.Add((personaId, requesterId));
        var item = _list.FirstOrDefault(r => r.RequesterId == requesterId);
        if (item != null) _list.Remove(item);
        return Task.CompletedTask;
    }

    public Task BlockRequestAsync(PublicIdentityId personaId, PublicIdentityId requesterId, CancellationToken ct = default)
    {
        Blocked.Add((personaId, requesterId));
        var item = _list.FirstOrDefault(r => r.RequesterId == requesterId);
        if (item != null) _list.Remove(item);
        return Task.CompletedTask;
    }

    public Task<DomainResult<ChannelId>> AcceptGroupInviteAsync(
        PublicIdentityId personaId, InvitationId invitationId, CancellationToken ct = default)
    {
        AcceptedGroupInvites.Add((personaId, invitationId));
        var item = _groupList.FirstOrDefault(i => i.InvitationId == invitationId);
        if (item != null) _groupList.Remove(item);
        return Task.FromResult(DomainResult<ChannelId>.Success(AcceptedGroupChannelId));
    }

    public Task<DomainResult> DeclineGroupInviteAsync(
        PublicIdentityId personaId, InvitationId invitationId, CancellationToken ct = default)
    {
        DeclinedGroupInvites.Add((personaId, invitationId));
        var item = _groupList.FirstOrDefault(i => i.InvitationId == invitationId);
        if (item != null) _groupList.Remove(item);
        return Task.FromResult(DomainResult.Success());
    }

    public void Dispose()
    {
        _view.Dispose();
        _groupView.Dispose();
        _count.Dispose();
    }
}
