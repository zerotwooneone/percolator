// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Inspector;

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
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Inspector.Services;
using Percolator.Desktop.Features.Inspector.ViewModels;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Tests.Features.Chats;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security;
using R3;

[TestFixture]
public sealed class ProfileInspectorViewModelTests
{
    private ShellNavigationStateService _navigation = null!;
    private Percolator.Infrastructure.Events.InMemoryEventBus _eventBus = null!;
    private Mock<ICurrentPersonaService> _currentPersonaMock = null!;
    private FakeConversationStateService _conversations = null!;
    private Mock<IRelayStateService> _relayStateMock = null!;
    private Mock<IPeerContactQueryService> _peerContactQueryMock = null!;
    private Mock<IPersonaAvatarCache> _avatarCacheMock = null!;
    private Mock<IGroupMemberQueryService> _groupMembersMock = null!;
    private Mock<IGroupEpochQueryService> _groupEpochsMock = null!;
    private Mock<IConversationMuteStateService> _muteMock = null!;
    private Mock<IInspectorActionService> _actionsMock = null!;
    private Mock<IClipboardService> _clipboardMock = null!;
    private Mock<IDialogService> _dialogsMock = null!;
    private Mock<IWindowManager> _windowsMock = null!;
    private Subject<ActivePersonaModel?> _personaChanged = null!;
    private ObservableList<RelayChannelModel> _relayList = null!;
    private PublicIdentityId _personaId;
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

        _eventBus = new Percolator.Infrastructure.Events.InMemoryEventBus(
            NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance);
        _navigation = new ShellNavigationStateService(
            _eventBus, NullLogger<ShellNavigationStateService>.Instance);
        _currentPersonaMock = new Mock<ICurrentPersonaService>();
        _conversations = new FakeConversationStateService();
        _relayStateMock = new Mock<IRelayStateService>();
        _peerContactQueryMock = new Mock<IPeerContactQueryService>();
        _avatarCacheMock = new Mock<IPersonaAvatarCache>();
        _groupMembersMock = new Mock<IGroupMemberQueryService>();
        _groupEpochsMock = new Mock<IGroupEpochQueryService>();
        _muteMock = new Mock<IConversationMuteStateService>();
        _actionsMock = new Mock<IInspectorActionService>();
        _clipboardMock = new Mock<IClipboardService>();
        _dialogsMock = new Mock<IDialogService>();
        _windowsMock = new Mock<IWindowManager>();
        _personaChanged = new Subject<ActivePersonaModel?>();
        _personaId = PublicIdentityId.New();

        _currentPersonaMock.Setup(p => p.CurrentPersona)
            .Returns(new ActivePersonaModel(_personaId, "Alice"));
        _currentPersonaMock.Setup(p => p.CurrentPersonaChanged).Returns(_personaChanged);

        _relayList = new ObservableList<RelayChannelModel>();
        _relayStateMock.Setup(r => r.Relays).Returns(_relayList.CreateView(r => r));

        _peerContactQueryMock
            .Setup(q => q.GetPeerVerificationAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<PublicIdentityId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((PublicIdentityId owner, PublicIdentityId peer, CancellationToken _) =>
                new PeerVerificationReadModel(
                    peer, null, IdentityVerificationStatus.Default, false, null, null));

        _muteMock
            .Setup(m => m.GetMuteStateAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<ChannelId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ConversationMuteState.Off.Instance);

        _avatarCacheMock
            .Setup(c => c.GetPeerAvatarAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<PublicIdentityId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((byte[]?)null);

        _groupMembersMock
            .Setup(g => g.GetGroupMembersAsync(It.IsAny<ChannelId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GroupMemberReadModel>());
        _groupEpochsMock
            .Setup(g => g.GetCurrentEpochAsync(It.IsAny<ChannelId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((uint?)null);
        _actionsMock
            .Setup(a => a.GetPeerProfilesAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<IReadOnlyList<PublicIdentityId>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<PublicIdentityId, PeerProfileReadModel>());
        _dialogsMock
            .Setup(d => d.ShowAsync(It.IsAny<DialogRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DialogResult.Primary);
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_previousSyncContext);
        _personaChanged.Dispose();
        _conversations.Dispose();
        _navigation.Dispose();
        _eventBus.Dispose();
    }

    private ProfileInspectorViewModel CreateViewModel() => new(
        _navigation,
        _currentPersonaMock.Object,
        _conversations,
        _relayStateMock.Object,
        _peerContactQueryMock.Object,
        _avatarCacheMock.Object,
        _groupMembersMock.Object,
        _groupEpochsMock.Object,
        _muteMock.Object,
        _actionsMock.Object,
        _clipboardMock.Object,
        _dialogsMock.Object,
        _windowsMock.Object,
        _eventBus,
        TimeProvider.System,
        NullLogger<ProfileInspectorViewModel>.Instance);

    [Test]
    public void OpenInspector_DirectPeer_PopulatesPeerSurface()
    {
        using var vm = CreateViewModel();
        var peerId = PublicIdentityId.New();
        _conversations.RegisterDirectConversation(peerId, "Bob");
        _actionsMock
            .Setup(a => a.GetPeerProfileAsync(_personaId, peerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PeerProfileReadModel(peerId, "Bob's display", "hi there", false, 1, DateTimeOffset.UtcNow));

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerId));

        vm.HasDirectPeer.Should().BeTrue();
        vm.DirectPeer!.DisplayName.Should().Be("Bob's display");
        vm.DirectPeer.Bio.Should().Be("hi there");
        vm.DirectPeer.NeedsApproval.Should().BeFalse();
        vm.IsSafetyNumberExpanded.Should().BeFalse("clean pins stay collapsed");
        _navigation.IsInspectorOpen.CurrentValue.Should().BeTrue();
    }

    [Test]
    public void OpenInspector_DirectPeer_NeedsApproval_AutoExpandsSafetyNumber()
    {
        using var vm = CreateViewModel();
        var peerId = PublicIdentityId.New();
        _conversations.RegisterDirectConversation(peerId, "Mallory");
        var keyBytes = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        _peerContactQueryMock
            .Setup(q => q.GetPeerVerificationAsync(_personaId, peerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PeerVerificationReadModel(
                peerId, IdentityKey.FromSpan(keyBytes),
                IdentityVerificationStatus.Unverified, true, null, SafetyNumber.Create(new string('1', 60)).Value));

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerId));

        vm.DirectPeer.Should().NotBeNull();
        vm.DirectPeer!.NeedsApproval.Should().BeTrue();
        vm.DirectPeer.FormattedSafetyNumber.Should().Be(
            SafetyNumberGenerator.FormatSafetyNumberBlocks(SafetyNumber.Create(new string('1', 60)).Value!));
        vm.IsSafetyNumberExpanded.Should().BeTrue("pending approval forces the expander open");
        vm.IsMarkedVerified.Should().BeFalse();
    }

    [Test]
    public void OpenInspector_DirectPeer_Verified_MarksVerified()
    {
        using var vm = CreateViewModel();
        var peerId = PublicIdentityId.New();
        _conversations.RegisterDirectConversation(peerId, "Bob");
        var keyBytes = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        _peerContactQueryMock
            .Setup(q => q.GetPeerVerificationAsync(_personaId, peerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PeerVerificationReadModel(
                peerId, IdentityKey.FromSpan(keyBytes),
                IdentityVerificationStatus.Verified, false, DateTimeOffset.UtcNow, SafetyNumber.Create(new string('9', 60)).Value));

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerId));

        vm.IsMarkedVerified.Should().BeTrue();
        vm.DirectPeer!.VerifiedAtUtc.Should().NotBeNull();
    }

    [Test]
    public async Task AcknowledgeKeyChange_CallsWorkflowAndRefreshes()
    {
        using var vm = CreateViewModel();
        var peerId = PublicIdentityId.New();
        _conversations.RegisterDirectConversation(peerId, "Bob");
        var keyBytes = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var key = IdentityKey.FromSpan(keyBytes);

        var calls = 0;
        _peerContactQueryMock
            .Setup(q => q.GetPeerVerificationAsync(_personaId, peerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new PeerVerificationReadModel(
                peerId, key,
                calls++ == 0 ? IdentityVerificationStatus.Unverified : IdentityVerificationStatus.Default,
                calls <= 1, null, SafetyNumber.Create(new string('1', 60)).Value));

        _actionsMock
            .Setup(a => a.AcknowledgeKeyChangeAsync(
                _personaId, peerId, It.IsAny<IdentityKey>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerId));
        vm.DirectPeer!.NeedsApproval.Should().BeTrue();

        await vm.AcknowledgeKeyChangeCommand.ExecuteAsync(null);

        _actionsMock.Verify(a => a.AcknowledgeKeyChangeAsync(
            _personaId, peerId, It.Is<IdentityKey>(k => k.ToArray().SequenceEqual(keyBytes)),
            It.IsAny<CancellationToken>()), Times.Once);
        vm.DirectPeer!.NeedsApproval.Should().BeFalse();
        vm.ErrorMessage.Should().BeNull();
    }

    [Test]
    public void OpenInspector_Group_PopulatesMembersAndEpoch()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        var bobId = PublicIdentityId.New();
        _groupMembersMock
            .Setup(g => g.GetGroupMembersAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GroupMemberReadModel>
            {
                new(_personaId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow)),
                new(bobId, ChannelRole.Member, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow))
            });
        _groupEpochsMock
            .Setup(g => g.GetCurrentEpochAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((uint?)7u);

        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        vm.HasGroup.Should().BeTrue();
        vm.Group!.Title.Should().Be("Team");
        vm.Group.CurrentEpoch.Should().Be(7u);
        vm.Group.IsLocalPersonaAdmin.Should().BeTrue();
        vm.Group.Members.Should().HaveCount(2);
        vm.Group.Members.Single(m => m.MemberId == bobId).CanEvict.Should().BeTrue(
            "admin can evict other members");
        vm.Group.Members.Single(m => m.MemberId == _personaId).CanEvict.Should().BeFalse(
            "admin cannot evict themselves via the evict button");
        vm.TitleDraft.Should().Be("Team");
    }

    [Test]
    public void OpenInspector_Relay_PopulatesEntryFields()
    {
        using var vm = CreateViewModel();
        var relayId = PublicIdentityId.New();
        var endpoint = RelayEndpoint.Parse("percolator://relay.example.com:5144");
        _relayList.Add(new RelayChannelModel(relayId, "Home Relay", endpoint,
            RelayConnectionStatus.Connected, latencyMs: 42));
        var signingKey = IdentityKey.FromSpan(Enumerable.Range(0, 32).Select(i => (byte)(i + 9)).ToArray());
        _actionsMock
            .Setup(a => a.GetRelayEntryAsync(relayId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RelayDirectoryEntry(
                relayId, "Home Relay", endpoint, true,
                new List<PublicIdentityId> { _personaId }, null, signingKey));

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.Relay, relayId));

        vm.HasRelay.Should().BeTrue();
        vm.Relay!.DisplayName.Should().Be("Home Relay");
        vm.Relay.IsSelfHosted.Should().BeTrue();
        vm.Relay.HostingKindText.Should().Be("Self-hosted exchange");
        vm.Relay.SigningPublicKeyHex.Should().Be(Convert.ToHexString(signingKey.Span));
        vm.Relay.LatencyMs.Should().Be(42);
        vm.Relay.EndpointHostPort.Should().Be("relay.example.com:5144");
    }

    [Test]
    public async Task CopyEndpointCommand_WritesHostPortToClipboard()
    {
        using var vm = CreateViewModel();
        var relayId = PublicIdentityId.New();
        var endpoint = RelayEndpoint.Parse("percolator://relay.example.com:5144");
        _relayList.Add(new RelayChannelModel(relayId, "Home Relay", endpoint));
        _actionsMock
            .Setup(a => a.GetRelayEntryAsync(relayId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RelayDirectoryEntry(
                relayId, "Home Relay", endpoint, false,
                new List<PublicIdentityId> { _personaId }, null, null));

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.Relay, relayId));
        await vm.CopyEndpointCommand.ExecuteAsync(null);

        _clipboardMock.Verify(c => c.SetTextAsync("relay.example.com:5144"), Times.Once);
    }

    [Test]
    public void SelectedConversationChanged_WhileOpen_TracksNewTarget()
    {
        using var vm = CreateViewModel();
        var peerA = PublicIdentityId.New();
        var peerB = PublicIdentityId.New();
        var convA = ChannelId.New();
        var convB = ChannelId.New();
        _conversations.BackingList.Add(new ConversationSummaryModel(
            convA, peerA, "A", ConversationChannelKind.Direct, ConversationRouteType.Relayed,
            null, "", DateTimeOffset.UtcNow));
        _conversations.BackingList.Add(new ConversationSummaryModel(
            convB, peerB, "B", ConversationChannelKind.Direct, ConversationRouteType.Relayed,
            null, "", DateTimeOffset.UtcNow));

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerA));
        vm.DirectPeer!.PeerId.Should().Be(peerA);

        _navigation.SelectConversation(convB);

        vm.DirectPeer!.PeerId.Should().Be(peerB,
            "the drawer follows the selected conversation while it is open");
    }

    [Test]
    public async Task DeleteContact_Confirmed_CallsDeletionWorkflow()
    {
        using var vm = CreateViewModel();
        var peerId = PublicIdentityId.New();
        _conversations.RegisterDirectConversation(peerId, "Bob");
        _actionsMock
            .Setup(a => a.DeleteContactAsync(_personaId, peerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerId));
        await vm.DeleteContactCommand.ExecuteAsync(null);

        _actionsMock.Verify(a => a.DeleteContactAsync(
            _personaId, peerId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task SelectedMutePreset_AppliesThroughMuteService()
    {
        using var vm = CreateViewModel();
        var peerId = PublicIdentityId.New();
        var channelId = ChannelId.New();
        _conversations.BackingList.Add(new ConversationSummaryModel(
            channelId, peerId, "Bob", ConversationChannelKind.Direct, ConversationRouteType.Relayed,
            null, "", DateTimeOffset.UtcNow));

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerId));
        vm.SelectedMutePreset = MuteDurationPreset.Always;

        // fire-and-forget apply on the immediate sync context — yield until the mock records the call
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && _muteMock.Invocations.Count == 0)
        {
            await Task.Yield();
        }
        _muteMock.Verify(m => m.SetMuteAsync(
            _personaId, channelId, MuteDurationPreset.Always,
            It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public void CloseCommand_ClosesNavigationInspector()
    {
        using var vm = CreateViewModel();
        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, PublicIdentityId.New()));

        vm.CloseCommand.Execute(null);

        _navigation.IsInspectorOpen.CurrentValue.Should().BeFalse();
    }
}
