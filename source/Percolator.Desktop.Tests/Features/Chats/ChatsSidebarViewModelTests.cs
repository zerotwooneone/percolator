// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Linq;
using System.Threading;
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
using Percolator.PluginSdk.Events;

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
    private Mock<IEventSubscriber> _eventSubscriberMock = null!;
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
        _eventSubscriberMock = new Mock<IEventSubscriber>();
        _inspectorActionsMock
            .Setup(a => a.GetGroupAvatarBytesAsync(It.IsAny<ChannelId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((byte[]?)null);

        _relayId = PublicIdentityId.New();
        _personaId = PublicIdentityId.New();
        _currentPersonaMock.SetupGet(p => p.CurrentPersona)
            .Returns(new ActivePersonaModel(_personaId, "Alice"));
        _currentPersonaMock.SetupGet(p => p.CurrentPersonaChanged)
            .Returns(R3.Observable.Empty<ActivePersonaModel?>());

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
            _eventSubscriberMock.Object,
            NullLogger<ChatsSidebarViewModel>.Instance);
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var logger = NullLogger<ChatsSidebarViewModel>.Instance;

        var settings = _settingsMock.Object;
        var inspector = _inspectorActionsMock.Object;
        var subscriber = _eventSubscriberMock.Object;
        Action act1 = () => new ChatsSidebarViewModel(null!, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, subscriber, logger);
        Action act2 = () => new ChatsSidebarViewModel(_navigationService, null!, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, subscriber, logger);
        Action act3 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, null!, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, subscriber, logger);
        Action act4 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, null!, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, subscriber, logger);
        Action act5 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, null!, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, inspector, subscriber, logger);
        Action act6 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, null!, _peerDeletionWorkflowMock.Object, settings, inspector, subscriber, logger);
        Action act7 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, null!, settings, inspector, subscriber, logger);
        Action act8 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, null!, _inspectorActionsMock.Object, subscriber, logger);
        Action act9 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, null!, subscriber, logger);
        Action act10 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, _inspectorActionsMock.Object, subscriber, null!);
        Action act11 = () => new ChatsSidebarViewModel(_navigationService, _fakeConversationService, _relayStateServiceMock.Object, _currentPersonaMock.Object, _windowManagerMock.Object, _dialogServiceMock.Object, _peerDeletionWorkflowMock.Object, settings, _inspectorActionsMock.Object, null!, logger);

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
    public void GroupConversations_FillAvatarBytesFromBlobStore()
    {
        var avatarBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        var channelId = ChannelId.New();
        _inspectorActionsMock
            .Setup(a => a.GetGroupAvatarBytesAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(avatarBytes);

        using var vm = CreateViewModel();
        var groupConv = new ConversationSummaryModel(
            channelId, PublicIdentityId.New(), "Ops Group", ConversationChannelKind.Group,
            ConversationRouteType.Relayed, _relayId, "", DateTimeOffset.UtcNow);
        _fakeConversationService.BackingList.Add(groupConv);

        _navigationService.NavigateToRelay(_relayId);

        vm.GroupConversations.Should().ContainSingle()
            .Which.AvatarBytes.Should().BeSameAs(avatarBytes,
                "group rows resolve their encrypted avatar through the inspector action facade");
    }
}
