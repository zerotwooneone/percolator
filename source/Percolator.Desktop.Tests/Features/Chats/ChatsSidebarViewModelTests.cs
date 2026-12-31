// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using ObservableCollections;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using R3;

[TestFixture]
public sealed class ChatsSidebarViewModelTests
{
    private ShellNavigationStateService _navigationService = null!;
    private FakeConversationStateService _fakeConversationService = null!;
    private Mock<IRelayStateService> _relayStateServiceMock = null!;
    private Mock<ICurrentPersonaService> _currentPersonaMock = null!;
    private Mock<IWindowManager> _windowManagerMock = null!;
    private Mock<IDialogService> _dialogServiceMock = null!;
    private Mock<Percolator.Application.Connections.IPeerDeletionWorkflow> _peerDeletionWorkflowMock = null!;
    private Mock<IDesktopSettingsRepository> _settingsMock = null!;
    private Mock<Percolator.Desktop.Features.Inspector.Services.IInspectorActionService> _inspectorActionsMock = null!;
    private Mock<IConversationMuteStateService> _muteStateMock = null!;
    private ObservableList<RelayChannelModel> _relaysList = null!;
    private SynchronizationContext? _previousSyncContext;

    private PublicIdentityId _relayId;
    private PublicIdentityId _personaId;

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
        _fakeConversationService = new FakeConversationStateService();
        _relayStateServiceMock = new Mock<IRelayStateService>();
        _currentPersonaMock = new Mock<ICurrentPersonaService>();
        _windowManagerMock = new Mock<IWindowManager>();
        _dialogServiceMock = new Mock<IDialogService>();
        _peerDeletionWorkflowMock = new Mock<Percolator.Application.Connections.IPeerDeletionWorkflow>();
        _settingsMock = new Mock<IDesktopSettingsRepository>();
        _inspectorActionsMock = new Mock<Percolator.Desktop.Features.Inspector.Services.IInspectorActionService>();
        _inspectorActionsMock
            .Setup(a => a.GetGroupAvatarBytesAsync(It.IsAny<ChannelId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((byte[]?)null);
        _muteStateMock = new Mock<IConversationMuteStateService>();
        _muteStateMock
            .SetupGet(m => m.ConversationMuteChanged)
            .Returns(R3.Observable.Empty<ConversationMuteChanged>());

        _relayId = PublicIdentityId.New();
        _personaId = PublicIdentityId.New();
        _currentPersonaMock.SetupGet(p => p.CurrentPersona)
            .Returns(new ActivePersonaModel(_personaId, "Alice"));

        _relaysList = new ObservableList<RelayChannelModel>();
        _relaysList.Add(new RelayChannelModel(_relayId, "Primary Post Office", RelayEndpoint.Parse("127.0.0.1:5100")));
        var relaysView = _relaysList.CreateView(r => r);
        _relayStateServiceMock.SetupGet(r => r.Relays).Returns(relaysView);
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_previousSyncContext);
        _navigationService.Dispose();
        _fakeConversationService.Dispose();
    }

    private ChatsSidebarViewModel CreateViewModel()
    {
        return new ChatsSidebarViewModel(
            _navigationService,
            _fakeConversationService,
            _relayStateServiceMock.Object,
            _currentPersonaMock.Object,
            _windowManagerMock.Object,
            _dialogServiceMock.Object,
            _peerDeletionWorkflowMock.Object,
            _settingsMock.Object,
            _inspectorActionsMock.Object,
            _muteStateMock.Object,
            TimeProvider.System,
            NullLogger<ChatsSidebarViewModel>.Instance);
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var logger = NullLogger<ChatsSidebarViewModel>.Instance;

        var settings = _settingsMock.Object;
        var inspector = _inspectorActionsMock.Object;
        var muteState = _muteStateMock.Object;
        var timeProvider = TimeProvider.System;
        Action act1 = () => new ChatsSidebarViewModel(null!, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, muteState, timeProvider, logger);
        Action act2 = () => new ChatsSidebarViewModel(_navigationService, null!, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, muteState, timeProvider, logger);
        Action act3 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, null!, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, muteState, timeProvider, logger);
        Action act4 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, null!, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, muteState, timeProvider, logger);
        Action act5 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, null!, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, muteState, timeProvider, logger);
        Action act6 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, null!, _peerDeletionWorkflowMock.Object, settings, inspector, muteState, timeProvider, logger);
        Action act7 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, null!, settings, inspector, muteState, timeProvider, logger);
        Action act8 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, null!, inspector, muteState, timeProvider, logger);
        Action act9 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, null!, muteState, timeProvider, logger);
        Action act10 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, muteState, timeProvider, null!);
        Action act11 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, null!, timeProvider, logger);
        Action act12 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, muteState, null!, logger);

        act1.Should().Throw<ArgumentNullException>();
        act2.Should().Throw<ArgumentNullException>();
        act3.Should().Throw<ArgumentNullException>();
        act4.Should().Throw<ArgumentNullException>();
        act5.Should().Throw<ArgumentNullException>();
        act6.Should().Throw<ArgumentNullException>();
        act7.Should().Throw<ArgumentNullException>();
        act8.Should().Throw<ArgumentNullException>();
        act9.Should().Throw<ArgumentNullException>();
        act10.Should().Throw<ArgumentNullException>();
        act11.Should().Throw<ArgumentNullException>();
        act12.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public void WhenNoRelaySelected_ShowsZeroRelayStateAndNoConversations()
    {
        using var vm = CreateViewModel();
        var now = DateTimeOffset.UtcNow;

        _fakeConversationService.BackingList.Add(new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, _relayId, "", now));
        _navigationService.NavigateLeftRail(LeftRailTarget.None);

        vm.HeaderTitle.Should().Be("Percolator");
        vm.HasNoRelaySelected.Should().BeTrue();
        vm.HasSelectedRelay.Should().BeFalse();
        vm.SelectedRelayId.Should().BeNull();
        vm.DirectConversations.Should().BeEmpty();
        vm.GroupConversations.Should().BeEmpty();
        vm.HasAnyConversations.Should().BeFalse();
    }

    [Test]
    public void WhenRelaySelected_SplitsConversationsIntoDirectAndGroupSections()
    {
        using var vm = CreateViewModel();
        var now = DateTimeOffset.UtcNow;

        var directOnRelay = new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Charlie Relay", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, _relayId, "", now);
        var groupOnRelay = new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Ops Group", ConversationChannelKind.Group,
            ConversationRouteType.Relayed, _relayId, "", now);
        var directOnOtherRelay = new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Eve Other Relay", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, PublicIdentityId.New(), "", now);
        var unrelayed = new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "No Relay Peer", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, null, "", now);

        _fakeConversationService.BackingList.Add(directOnRelay);
        _fakeConversationService.BackingList.Add(groupOnRelay);
        _fakeConversationService.BackingList.Add(directOnOtherRelay);
        _fakeConversationService.BackingList.Add(unrelayed);

        _navigationService.NavigateToRelay(_relayId);

        vm.HeaderTitle.Should().Be("Primary Post Office");
        vm.HasSelectedRelay.Should().BeTrue();
        vm.SelectedRelayId.Should().Be(_relayId);
        vm.DirectConversations.Should().ContainSingle();
        vm.DirectConversations.First().DisplayName.Should().Be("Charlie Relay");
        vm.GroupConversations.Should().ContainSingle();
        vm.GroupConversations.First().DisplayName.Should().Be("Ops Group");
        vm.DirectCount.Should().Be(1);
        vm.GroupCount.Should().Be(1);
        vm.HasDirectConversations.Should().BeTrue();
        vm.HasGroupConversations.Should().BeTrue();
        vm.HasAnyConversations.Should().BeTrue();
    }

    [Test]
    public void WhenRelaySelected_SetsSelectedRelayEndpointFromRelayDirectory()
    {
        using var vm = CreateViewModel();

        _navigationService.NavigateToRelay(_relayId);

        vm.SelectedRelayEndpoint.Should().NotBeNull();
        vm.SelectedRelayEndpoint!.ToString().Should().Be("percolator://127.0.0.1:5100");
    }

    [Test]
    public void SelectingConversation_NotifiesShellNavigationService()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var directConv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, _relayId, "", DateTimeOffset.UtcNow);
        _fakeConversationService.BackingList.Add(directConv);

        _navigationService.NavigateToRelay(_relayId);

        vm.SelectedConversation = directConv;

        _navigationService.SelectedConversationId.CurrentValue.Should().Be(channelId);
    }

    [Test]
    public void SelectedConversationIdFromNavigation_UpdatesSelectedConversation()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var directConv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, _relayId, "", DateTimeOffset.UtcNow);
        _fakeConversationService.BackingList.Add(directConv);

        _navigationService.NavigateToRelay(_relayId);
        _navigationService.SelectConversation(channelId);

        vm.SelectedConversation.Should().NotBeNull();
        vm.SelectedConversation!.ConversationId.Should().Be(channelId);
    }

    [Test]
    public async Task OpenCreateGroupOnRelay_SeedsDialogWithSelectedRelayEndpoint()
    {
        using var vm = CreateViewModel();
        _navigationService.NavigateToRelay(_relayId);

        GroupCreationDialogParameter? captured = null;
        _windowManagerMock
            .Setup(w => w.ShowDialogAsync<
                GroupCreationDialogViewModel,
                GroupCreationDialogParameter,
                GroupCreationDialogResult>(
                    It.IsAny<GroupCreationDialogParameter>(), It.IsAny<Avalonia.Controls.Window?>()))
            .Callback<GroupCreationDialogParameter, Avalonia.Controls.Window?>((p, _) => captured = p)
            .ReturnsAsync((GroupCreationDialogResult?)null);

        await vm.OpenCreateGroupOnRelayCommand.ExecuteAsync(null);

        captured.Should().NotBeNull();
        captured!.ActivePersonaId.Should().Be(_personaId);
        captured.SelectedRelayIdentityId.Should().Be(vm.SelectedRelayId);
    }

    private static ConversationSummaryModel DirectOnRelay(ChannelId id, PublicIdentityId relayId, string name, DateTimeOffset lastActivityUtc) =>
        new(id, PublicIdentityId.New(), name, ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, relayId, "", lastActivityUtc);

    private static async Task WaitForOrderAsync(
        Func<IEnumerable<string>> actual, IReadOnlyList<string> expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (actual().SequenceEqual(expected)) return;
            await Task.Yield();
        }
        actual().Should().Equal(expected);
    }

    [Test]
    public async Task WhenRelaySelected_AppliesPersistedConversationOrderBeforeActivitySort()
    {
        var c1 = ChannelId.New();
        var c2 = ChannelId.New();
        var c3 = ChannelId.New();
        var now = DateTimeOffset.UtcNow;
        // Persisted order: c3 then c1; c2 unordered (newest activity) must sort after both.
        var persisted = new RelayChatOrderDto(new List<Guid> { c3.Value, c1.Value }, new List<Guid>());
        _settingsMock
            .Setup(s => s.GetAppSettingAsync(SidebarLayoutKeys.Chats(_personaId, _relayId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(System.Text.Json.JsonSerializer.Serialize(persisted));

        using var vm = CreateViewModel();
        _fakeConversationService.BackingList.Add(DirectOnRelay(c1, _relayId, "C1", now.AddMinutes(-30)));
        _fakeConversationService.BackingList.Add(DirectOnRelay(c2, _relayId, "C2", now));
        _fakeConversationService.BackingList.Add(DirectOnRelay(c3, _relayId, "C3", now.AddMinutes(-10)));

        _navigationService.NavigateToRelay(_relayId);

        await WaitForOrderAsync(
            () => vm.DirectConversations.Select(c => c.DisplayName).ToList(),
            new[] { "C3", "C1", "C2" });
    }

    [Test]
    public async Task ReorderDirectConversationAsync_ReordersListAndPersistsOrder()
    {
        var settings = new Dictionary<string, string>();
        _settingsMock
            .Setup(s => s.GetAppSettingAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string key, CancellationToken _) => settings.TryGetValue(key, out var v) ? v : null);
        _settingsMock
            .Setup(s => s.SetAppSettingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((k, v, _) => settings[k] = v)
            .Returns(Task.CompletedTask);

        var c1 = ChannelId.New();
        var c2 = ChannelId.New();
        var c3 = ChannelId.New();
        var now = DateTimeOffset.UtcNow;
        using var vm = CreateViewModel();
        _fakeConversationService.BackingList.Add(DirectOnRelay(c1, _relayId, "C1", now));
        _fakeConversationService.BackingList.Add(DirectOnRelay(c2, _relayId, "C2", now));
        _fakeConversationService.BackingList.Add(DirectOnRelay(c3, _relayId, "C3", now));
        _navigationService.NavigateToRelay(_relayId);
        await WaitForOrderAsync(
            () => vm.DirectConversations.Select(c => c.DisplayName).ToList(),
            new[] { "C1", "C2", "C3" });

        await vm.ReorderDirectConversationAsync(0, 2);

        vm.DirectConversations.Select(c => c.ConversationId).Should().Equal(c2, c3, c1);
        var key = SidebarLayoutKeys.Chats(_personaId, _relayId);
        settings.Should().ContainKey(key);
        var persisted = System.Text.Json.JsonSerializer.Deserialize<RelayChatOrderDto>(settings[key]);
        persisted!.DirectChannelIds.Should().Equal(c2.Value, c3.Value, c1.Value);
    }

    [Test]
    public void Refilter_PreservesModelIdentity_AndSelection_AcrossRefresh()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var directConv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, _relayId, "", DateTimeOffset.UtcNow);
        _fakeConversationService.BackingList.Add(directConv);
        _navigationService.NavigateToRelay(_relayId);
        _navigationService.SelectConversation(channelId);

        vm.SelectedConversation.Should().BeSameAs(directConv);

        // Simulate a reload: unread/snippet mutation plus collection churn triggers the
        // SyncInPlace refilter — surviving rows must keep their object identity.
        directConv.UnreadCount = 3;
        directConv.LastMessageSnippet = "new snippet";
        _fakeConversationService.BackingList.Remove(directConv);
        _fakeConversationService.BackingList.Add(directConv);

        vm.SelectedConversation.Should().BeSameAs(directConv);
        vm.DirectConversations.Should().ContainSingle()
            .Which.Should().BeSameAs(directConv);
    }

    [Test]
    public void SelectionFlags_TrackSelectedConversation_ForRowHighlight()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var directConv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, _relayId, "", DateTimeOffset.UtcNow);
        _fakeConversationService.BackingList.Add(directConv);

        _navigationService.NavigateToRelay(_relayId);
        directConv.IsSelected.Should().BeFalse();

        _navigationService.SelectConversation(channelId);

        directConv.IsSelected.Should().BeTrue(
            "ItemsRepeater rows highlight through the model's IsSelected flag");

        _navigationService.SelectConversation(null);
        directConv.IsSelected.Should().BeFalse();
    }

    [Test]
    public void OpenConversationInspector_DirectRow_SelectsBeforeOpeningInspector()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var peerId = PublicIdentityId.New();
        var conv = new ConversationSummaryModel(
            channelId, peerId, "Bob", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, _relayId, "", DateTimeOffset.UtcNow);
        _fakeConversationService.BackingList.Add(conv);
        _navigationService.NavigateToRelay(_relayId);

        // Records the inspector target at the moment selection changes: if the command
        // opened the inspector first, SelectedConversationId's subscriber would see a
        // live target and ProfileInspectorViewModel's close-handler would close it.
        InspectorTarget? targetAtSelectionTime = new InspectorTarget(InspectorTargetKind.Relay, peerId);
        using var sub = _navigationService.SelectedConversationId
            .Subscribe(_ => targetAtSelectionTime = _navigationService.ActiveInspectorTarget.CurrentValue);

        vm.OpenConversationInspectorCommand.Execute(conv);

        _navigationService.SelectedConversationId.CurrentValue.Should().Be(channelId);
        targetAtSelectionTime.Should().BeNull(
            "selection must fire before OpenInspector or the change would close the panel");
        _navigationService.ActiveInspectorTarget.CurrentValue.Should().BeEquivalentTo(
            new InspectorTarget(InspectorTargetKind.DirectPeer, peerId));
    }

    [Test]
    public void OpenConversationInspector_GroupRow_OpensGroupTarget()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var conv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Team", ConversationChannelKind.Group,
            ConversationRouteType.Relayed, _relayId, "", DateTimeOffset.UtcNow);
        _fakeConversationService.BackingList.Add(conv);
        _navigationService.NavigateToRelay(_relayId);

        vm.OpenConversationInspectorCommand.Execute(conv);

        _navigationService.ActiveInspectorTarget.CurrentValue.Should().BeEquivalentTo(
            new InspectorTarget(InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));
    }

    [Test]
    public void OpenConversationInspector_PendingOutboundRow_NoOps()
    {
        using var vm = CreateViewModel();
        var conv = new ConversationSummaryModel(
            conversationId: null, PublicIdentityId.New(), "Pending", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, _relayId, "", DateTimeOffset.UtcNow,
            isPendingOutbound: true);
        _fakeConversationService.BackingList.Add(conv);
        _navigationService.NavigateToRelay(_relayId);

        vm.OpenConversationInspectorCommand.Execute(conv);

        _navigationService.SelectedConversationId.CurrentValue.Should().BeNull();
        _navigationService.ActiveInspectorTarget.CurrentValue.Should().BeNull();
    }

    [Test]
    public async Task ToggleConversationMute_TogglesBetweenAlwaysAndOff()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var conv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, _relayId, "", DateTimeOffset.UtcNow);

        await vm.ToggleConversationMuteCommand.ExecuteAsync(conv);
        _muteStateMock.Verify(
            m => m.SetMuteAsync(_personaId, channelId, MuteDurationPreset.Always,
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()),
            Times.Once);

        conv.IsMuted = true;
        await vm.ToggleConversationMuteCommand.ExecuteAsync(conv);
        _muteStateMock.Verify(
            m => m.SetMuteAsync(_personaId, channelId, MuteDurationPreset.Off,
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task ClearConversationHistory_Confirmed_ClearsChannel()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var conv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            ConversationRouteType.Relayed, _relayId, "", DateTimeOffset.UtcNow);
        _dialogServiceMock
            .Setup(d => d.ShowAsync(It.IsAny<DialogRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DialogResult.Primary);

        await vm.ClearConversationHistoryCommand.ExecuteAsync(conv);

        _inspectorActionsMock.Verify(
            a => a.ClearChannelHistoryAsync(_personaId, channelId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task LeaveGroup_Confirmed_SelfEvictsThroughInspectorActions()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var conv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Team", ConversationChannelKind.Group,
            ConversationRouteType.Relayed, _relayId, "", DateTimeOffset.UtcNow);
        _dialogServiceMock
            .Setup(d => d.ShowAsync(It.IsAny<DialogRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DialogResult.Primary);

        await vm.LeaveGroupCommand.ExecuteAsync(conv);

        _inspectorActionsMock.Verify(
            a => a.EvictGroupMemberAsync(channelId, _personaId, _personaId, It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
