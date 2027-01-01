// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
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
    private Mock<Percolator.Desktop.Features.Inspector.Services.IInspectorActionService> _inspectorActionsMock = null!;
    private Mock<IConversationMuteStateService> _muteStateMock = null!;
    private Mock<IConversationPinStateService> _pinStateMock = null!;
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
        _inspectorActionsMock = new Mock<Percolator.Desktop.Features.Inspector.Services.IInspectorActionService>();
        _inspectorActionsMock
            .Setup(a => a.GetGroupAvatarBytesAsync(It.IsAny<ChannelId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((byte[]?)null);
        _muteStateMock = new Mock<IConversationMuteStateService>();
        _muteStateMock
            .SetupGet(m => m.ConversationMuteChanged)
            .Returns(R3.Observable.Empty<ConversationMuteChanged>());
        _pinStateMock = new Mock<IConversationPinStateService>();
        _pinStateMock
            .SetupGet(p => p.ConversationPinChanged)
            .Returns(R3.Observable.Empty<ConversationPinChanged>());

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
            _inspectorActionsMock.Object,
            _muteStateMock.Object,
            _pinStateMock.Object,
            TimeProvider.System,
            NullLogger<ChatsSidebarViewModel>.Instance);
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var logger = NullLogger<ChatsSidebarViewModel>.Instance;

        var inspector = _inspectorActionsMock.Object;
        var muteState = _muteStateMock.Object;
        var pinState = _pinStateMock.Object;
        var timeProvider = TimeProvider.System;
        Action act1 = () => new ChatsSidebarViewModel(null!, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, inspector, muteState, pinState, timeProvider, logger);
        Action act2 = () => new ChatsSidebarViewModel(_navigationService, null!, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, inspector, muteState, pinState, timeProvider, logger);
        Action act3 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, null!, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, inspector, muteState, pinState, timeProvider, logger);
        Action act4 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, null!, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, inspector, muteState, pinState, timeProvider, logger);
        Action act5 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, null!, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, inspector, muteState, pinState, timeProvider, logger);
        Action act6 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, null!, _peerDeletionWorkflowMock.Object, inspector, muteState, pinState, timeProvider, logger);
        Action act7 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, null!, inspector, muteState, pinState, timeProvider, logger);
        Action act8 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, null!, muteState, pinState, timeProvider, logger);
        Action act9 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, inspector, null!, pinState, timeProvider, logger);
        Action act10 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, inspector, muteState, null!, timeProvider, logger);
        Action act11 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, inspector, muteState, pinState, null!, logger);
        Action act12 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, inspector, muteState, pinState, timeProvider, null!);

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
            _relayId, "", now));
        _navigationService.NavigateLeftRail(LeftRailTarget.None);

        vm.HeaderTitle.Should().Be("Percolator");
        vm.HasNoRelaySelected.Should().BeTrue();
        vm.HasSelectedRelay.Should().BeFalse();
        vm.SelectedRelayId.Should().BeNull();
        vm.FilteredConversations.Should().BeEmpty();
        vm.HasAnyConversations.Should().BeFalse();
    }

    [Test]
    public void WhenRelaySelected_ShowsUnifiedDirectAndGroupList()
    {
        using var vm = CreateViewModel();
        var now = DateTimeOffset.UtcNow;

        var directOnRelay = new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Charlie Relay", ConversationChannelKind.Direct,
            _relayId, "", now);
        var groupOnRelay = new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Ops Group", ConversationChannelKind.Group,
            _relayId, "", now);
        var directOnOtherRelay = new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Eve Other Relay", ConversationChannelKind.Direct,
            PublicIdentityId.New(), "", now);
        var unrelayed = new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "No Relay Peer", ConversationChannelKind.Direct,
            null, "", now);

        _fakeConversationService.BackingList.Add(directOnRelay);
        _fakeConversationService.BackingList.Add(groupOnRelay);
        _fakeConversationService.BackingList.Add(directOnOtherRelay);
        _fakeConversationService.BackingList.Add(unrelayed);

        _navigationService.NavigateToRelay(_relayId);

        vm.HeaderTitle.Should().Be("Primary Post Office");
        vm.HasSelectedRelay.Should().BeTrue();
        vm.SelectedRelayId.Should().Be(_relayId);
        vm.SelectedFilter.Should().Be(ConversationListFilter.All);
        vm.FilteredConversations.Should().HaveCount(2);
        vm.FilteredConversations.Select(c => c.DisplayName)
            .Should().Equal(new[] { "Charlie Relay", "Ops Group" },
                "the unified list preserves the canonical service ordering across kinds");
        vm.HasAnyConversations.Should().BeTrue();
    }

    [Test]
    public void SetFilter_Direct_ListsOnlyDirectConversations()
    {
        using var vm = CreateViewModel();
        var now = DateTimeOffset.UtcNow;
        _fakeConversationService.BackingList.Add(new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            _relayId, "", now));
        _fakeConversationService.BackingList.Add(new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Team", ConversationChannelKind.Group,
            _relayId, "", now));
        _navigationService.NavigateToRelay(_relayId);

        vm.SetFilterCommand.Execute(ConversationListFilter.Direct);

        vm.IsFilterDirect.Should().BeTrue();
        vm.IsFilterAll.Should().BeFalse();
        vm.IsFilterGroups.Should().BeFalse();
        vm.FilteredConversations.Should().ContainSingle()
            .Which.DisplayName.Should().Be("Bob");
    }

    [Test]
    public void SetFilter_Groups_ListsOnlyGroupConversations()
    {
        using var vm = CreateViewModel();
        var now = DateTimeOffset.UtcNow;
        _fakeConversationService.BackingList.Add(new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            _relayId, "", now));
        _fakeConversationService.BackingList.Add(new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Team", ConversationChannelKind.Group,
            _relayId, "", now));
        _navigationService.NavigateToRelay(_relayId);

        vm.SetFilterCommand.Execute(ConversationListFilter.Groups);

        vm.IsFilterGroups.Should().BeTrue();
        vm.FilteredConversations.Should().ContainSingle()
            .Which.DisplayName.Should().Be("Team");
    }

    [Test]
    public void SetFilter_EmptyResult_ShowsFilterSpecificEmptyState()
    {
        using var vm = CreateViewModel();
        _fakeConversationService.BackingList.Add(new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            _relayId, "", DateTimeOffset.UtcNow));
        _navigationService.NavigateToRelay(_relayId);

        vm.EmptyStateText.Should().Be("No conversations on this relay.");

        vm.SetFilterCommand.Execute(ConversationListFilter.Groups);
        vm.FilteredConversations.Should().BeEmpty();
        vm.EmptyStateText.Should().Be("No groups on this relay.");

        _fakeConversationService.BackingList.Clear();
        vm.SetFilterCommand.Execute(ConversationListFilter.Direct);
        vm.FilteredConversations.Should().BeEmpty();
        vm.EmptyStateText.Should().Be("No direct messages on this relay.");
    }

    [Test]
    public async Task FilteredConversations_PreservesCanonicalServiceOrder()
    {
        using var vm = CreateViewModel();
        var now = DateTimeOffset.UtcNow;
        // Canonical order is owned by ConversationStateService (pinned first, then
        // recency) — the sidebar must not re-sort, only filter.
        _fakeConversationService.BackingList.Add(new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Pinned Old", ConversationChannelKind.Direct,
            _relayId, "", now.AddHours(-2), isPinned: true));
        _fakeConversationService.BackingList.Add(new ConversationSummaryModel(
            ChannelId.New(), PublicIdentityId.New(), "Recent", ConversationChannelKind.Group,
            _relayId, "", now));
        _navigationService.NavigateToRelay(_relayId);

        await WaitForOrderAsync(
            () => vm.FilteredConversations.Select(c => c.DisplayName).ToList(),
            new[] { "Pinned Old", "Recent" });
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
            _relayId, "", DateTimeOffset.UtcNow);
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
            _relayId, "", DateTimeOffset.UtcNow);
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
            relayId, "", lastActivityUtc);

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
    public void Refilter_PreservesModelIdentity_AndSelection_AcrossRefresh()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var directConv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            _relayId, "", DateTimeOffset.UtcNow);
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
        vm.FilteredConversations.Should().ContainSingle()
            .Which.Should().BeSameAs(directConv);
    }

    [Test]
    public void SelectionFlags_TrackSelectedConversation_ForRowHighlight()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var directConv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            _relayId, "", DateTimeOffset.UtcNow);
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
            _relayId, "", DateTimeOffset.UtcNow);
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
            _relayId, "", DateTimeOffset.UtcNow);
        _fakeConversationService.BackingList.Add(conv);
        _navigationService.NavigateToRelay(_relayId);

        vm.OpenConversationInspectorCommand.Execute(conv);

        _navigationService.ActiveInspectorTarget.CurrentValue.Should().BeEquivalentTo(
            new InspectorTarget(InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));
    }

    [Test]
    public void OpenConversationInspector_RowWithoutChannelId_NoOps()
    {
        using var vm = CreateViewModel();
        var conv = new ConversationSummaryModel(
            conversationId: null, PublicIdentityId.New(), "Pending", ConversationChannelKind.Direct,
            _relayId, "", DateTimeOffset.UtcNow);
        _fakeConversationService.BackingList.Add(conv);
        _navigationService.NavigateToRelay(_relayId);

        vm.OpenConversationInspectorCommand.Execute(conv);

        _navigationService.SelectedConversationId.CurrentValue.Should().BeNull();
        _navigationService.ActiveInspectorTarget.CurrentValue.Should().BeNull();
    }

    [Test]
    public async Task ToggleConversationPin_TogglesPinState()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var conv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            _relayId, "", DateTimeOffset.UtcNow);

        await vm.ToggleConversationPinCommand.ExecuteAsync(conv);
        _pinStateMock.Verify(
            p => p.SetPinnedAsync(_personaId, channelId, true, It.IsAny<CancellationToken>()),
            Times.Once);

        conv.IsPinned = true;
        await vm.ToggleConversationPinCommand.ExecuteAsync(conv);
        _pinStateMock.Verify(
            p => p.SetPinnedAsync(_personaId, channelId, false, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task ToggleConversationMute_TogglesBetweenAlwaysAndOff()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        var conv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Bob", ConversationChannelKind.Direct,
            _relayId, "", DateTimeOffset.UtcNow);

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
            _relayId, "", DateTimeOffset.UtcNow);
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
            _relayId, "", DateTimeOffset.UtcNow);
        _dialogServiceMock
            .Setup(d => d.ShowAsync(It.IsAny<DialogRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DialogResult.Primary);

        await vm.LeaveGroupCommand.ExecuteAsync(conv);

        _inspectorActionsMock.Verify(
            a => a.EvictGroupMemberAsync(channelId, _personaId, _personaId, It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
