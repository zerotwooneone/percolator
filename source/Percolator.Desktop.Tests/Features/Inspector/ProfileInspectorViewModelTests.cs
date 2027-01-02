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
using Percolator.Domain.Identities.Model;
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
    private Mock<IGroupProfileQueryService> _groupProfileMock = null!;
    private Mock<IFilePickerService> _filePickerMock = null!;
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
        _groupProfileMock = new Mock<IGroupProfileQueryService>();
        _filePickerMock = new Mock<IFilePickerService>();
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
        _groupProfileMock.Object,
        _muteMock.Object,
        _actionsMock.Object,
        _clipboardMock.Object,
        _dialogsMock.Object,
        _windowsMock.Object,
        _filePickerMock.Object,
        new ImageDownscalerService(),
        Mock.Of<IToastService>(),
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
    public async Task LoadInviteCandidates_FiltersToActiveContactsAndEnrichesAvatars()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        var memberId = PublicIdentityId.New();
        _groupMembersMock
            .Setup(g => g.GetGroupMembersAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GroupMemberReadModel>
            {
                new(_personaId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow)),
                new(memberId, ChannelRole.Member, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow))
            });
        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        var activePeer = PublicIdentityId.New();
        var pendingPeer = PublicIdentityId.New();
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        _peerContactQueryMock
            .Setup(q => q.GetContactSummariesAsync(_personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PeerContactSummaryReadModel>
            {
                new(activePeer, activePeer.ToString(), PeerTrustLevel.Tofu, ContactState.Active,
                    DateTimeOffset.UtcNow, false),
                new(memberId, "Carol", PeerTrustLevel.Tofu, ContactState.Active,
                    DateTimeOffset.UtcNow, false),
                new(pendingPeer, "Dave", PeerTrustLevel.Untrusted, ContactState.PendingApproval,
                    DateTimeOffset.UtcNow, false),
            });
        _actionsMock
            .Setup(a => a.GetPeerProfilesAsync(
                _personaId, It.Is<IReadOnlyList<PublicIdentityId>>(ids => ids.Contains(activePeer)),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<PublicIdentityId, PeerProfileReadModel>
            {
                [activePeer] = new(activePeer, "Bob", null, false, 0u, DateTimeOffset.UtcNow),
            });
        _avatarCacheMock
            .Setup(c => c.GetPeerAvatarAsync(_personaId, activePeer, It.IsAny<CancellationToken>()))
            .ReturnsAsync(png);

        await vm.LoadInviteCandidatesCommand.ExecuteAsync(null);

        var candidate = vm.InviteCandidates.Should().ContainSingle().Subject;
        candidate.PeerId.Should().Be(activePeer,
            "members and non-Active contacts are excluded from the invite flyout");
        candidate.DisplayName.Should().Be("Bob",
            "the profile display name wins over the contact nickname (a peer-id fallback)");
        candidate.AvatarBytes.Should().BeSameAs(png,
            "candidates surface the persona avatar cache, same source as the member list");
        vm.ShowInviteEmptyState.Should().BeFalse();
    }

    [Test]
    public async Task LoadInviteCandidates_WhenNoEligibleContacts_ShowsEmptyState()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        _groupMembersMock
            .Setup(g => g.GetGroupMembersAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GroupMemberReadModel>
            {
                new(_personaId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow))
            });
        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));
        _peerContactQueryMock
            .Setup(q => q.GetContactSummariesAsync(_personaId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<PeerContactSummaryReadModel>
            {
                new(PublicIdentityId.New(), "Dave", PeerTrustLevel.Untrusted, ContactState.PendingApproval,
                    DateTimeOffset.UtcNow, false),
            });

        await vm.LoadInviteCandidatesCommand.ExecuteAsync(null);

        vm.InviteCandidates.Should().BeEmpty();
        vm.ShowInviteEmptyState.Should().BeTrue();
    }

    [Test]
    public async Task InviteMemberAsAdmin_PassesAdminRoleToActionService()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        _groupMembersMock
            .Setup(g => g.GetGroupMembersAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GroupMemberReadModel>
            {
                new(_personaId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow))
            });
        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        var candidateId = PublicIdentityId.New();
        var candidate = new Percolator.Desktop.Features.Inspector.Models.PeerInviteCandidateModel(
            candidateId, "Bob", null);
        vm.InviteCandidates.Add(candidate);
        _actionsMock
            .Setup(a => a.InviteGroupMemberAsync(
                channelId, _personaId, candidateId, ChannelRole.Admin, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult<Percolator.Apps.Chat.Features.GroupInvitations.InvitationId>.Success(
                Percolator.Apps.Chat.Features.GroupInvitations.InvitationId.New()));

        await vm.InviteMemberAsAdminCommand.ExecuteAsync(candidate);

        _actionsMock.Verify(a => a.InviteGroupMemberAsync(
            channelId, _personaId, candidateId, ChannelRole.Admin, It.IsAny<CancellationToken>()));
        vm.InviteCandidates.Should().BeEmpty();
        vm.IsInviteBusy.Should().BeFalse();
    }

    [Test]
    public void OpenInspector_Group_MarksInvitedMembers()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        var invitedId = PublicIdentityId.New();
        var activeId = PublicIdentityId.New();
        _groupMembersMock
            .Setup(g => g.GetGroupMembersAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GroupMemberReadModel>
            {
                new(_personaId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow)),
                new(invitedId, ChannelRole.Member, new MembershipState.Invited(_personaId, DateTimeOffset.UtcNow)),
                new(activeId, ChannelRole.Member, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow))
            });

        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        vm.Group!.Members.Single(m => m.MemberId == invitedId).IsInvited.Should().BeTrue();
        vm.Group.Members.Single(m => m.MemberId == invitedId).IsActive.Should().BeFalse();
        vm.Group.Members.Single(m => m.MemberId == activeId).IsInvited.Should().BeFalse();
    }

    [Test]
    public void OpenMemberInspector_SelfMember_DoesNotNavigate()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        _groupMembersMock
            .Setup(g => g.GetGroupMembersAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GroupMemberReadModel>
            {
                new(_personaId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow))
            });
        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        var self = vm.Group!.Members.Single(m => m.MemberId == _personaId);
        vm.OpenMemberInspectorCommand.Execute(self);

        _navigation.ActiveInspectorTarget.CurrentValue.Should().BeEquivalentTo(
            new InspectorTarget(InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)),
            "opening your own member row must not navigate to a broken self Contact Info");
    }

    [Test]
    public async Task ClearHistory_GroupTarget_ClearsGroupChannel()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        _groupMembersMock
            .Setup(g => g.GetGroupMembersAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GroupMemberReadModel>
            {
                new(_personaId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow))
            });
        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        await vm.ClearHistoryCommand.ExecuteAsync(null);

        _actionsMock.Verify(
            a => a.ClearChannelHistoryAsync(_personaId, channelId, It.IsAny<CancellationToken>()),
            Times.Once);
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
    public void SelectedConversationChanged_WhileOpen_ClosesInspector()
    {
        using var vm = CreateViewModel();
        var peerA = PublicIdentityId.New();
        var peerB = PublicIdentityId.New();
        var convA = ChannelId.New();
        var convB = ChannelId.New();
        _conversations.BackingList.Add(new ConversationSummaryModel(
            convA, peerA, "A", ConversationChannelKind.Direct,
            null, "", DateTimeOffset.UtcNow));
        _conversations.BackingList.Add(new ConversationSummaryModel(
            convB, peerB, "B", ConversationChannelKind.Direct,
            null, "", DateTimeOffset.UtcNow));

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerA));
        vm.DirectPeer!.PeerId.Should().Be(peerA);
        _navigation.IsInspectorOpen.CurrentValue.Should().BeTrue();

        _navigation.SelectConversation(convB);

        _navigation.IsInspectorOpen.CurrentValue.Should().BeFalse(
            "the inspector is a per-conversation surface, not a master-detail companion");
    }

    [Test]
    public void InspectorTitle_ReflectsOpenVariant()
    {
        using var vm = CreateViewModel();
        vm.InspectorTitle.Should().Be("Inspector");

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, PublicIdentityId.New()));
        vm.InspectorTitle.Should().Be("Contact Info");

        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));
        vm.InspectorTitle.Should().Be("Group Info");

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.Relay, PublicIdentityId.New()));
        vm.InspectorTitle.Should().Be("Relay Info");
    }

    [Test]
    public void OpenInspector_DirectPeer_LoadsPersistedTimerOption()
    {
        using var vm = CreateViewModel();
        var peerId = PublicIdentityId.New();
        var channelId = ChannelId.New();
        _conversations.BackingList.Add(new ConversationSummaryModel(
            channelId, peerId, "Bob", ConversationChannelKind.Direct,
            null, "", DateTimeOffset.UtcNow));
        _actionsMock
            .Setup(a => a.GetDirectChannelTimerAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((uint?)300u);

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerId));

        vm.SelectedTimerOption.Should().NotBeNull();
        vm.SelectedTimerOption!.Seconds.Should().Be(300u);
    }

    [Test]
    public async Task SelectedTimerOption_AppliesImmediatelyToDirectChannel()
    {
        using var vm = CreateViewModel();
        var peerId = PublicIdentityId.New();
        var channelId = ChannelId.New();
        _conversations.BackingList.Add(new ConversationSummaryModel(
            channelId, peerId, "Bob", ConversationChannelKind.Direct,
            null, "", DateTimeOffset.UtcNow));

        var applied = new TaskCompletionSource<uint?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _actionsMock
            .Setup(a => a.SetDisappearingTimerAsync(channelId, It.IsAny<uint?>(), It.IsAny<CancellationToken>()))
            .Callback<ChannelId, uint?, CancellationToken>((_, s, _) => applied.TrySetResult(s))
            .ReturnsAsync(DomainResult.Success());

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerId));
        vm.SelectedTimerOption = Percolator.Desktop.Features.Inspector.Models.DisappearingTimerOption.All
            .Single(o => o.Seconds == 300u);

        var appliedSeconds = await applied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        appliedSeconds.Should().Be(300u, "apply-on-select persists the preset without an Apply button");
    }

    [Test]
    public void TimerOptions_HasNoOffPreset_AndNullTimerStaysUnselected()
    {
        var options = Percolator.Desktop.Features.Inspector.Models.DisappearingTimerOption.All;

        options.Should().NotContain(o => o.Seconds == 0,
            "Desktop offers no 'Off' preset even though the protocol keeps null timers valid");
        Percolator.Desktop.Features.Inspector.Models.DisappearingTimerOption.ForSeconds(null)
            .Should().BeNull("a null persisted timer leaves the combo unselected rather than lying");
    }

    [Test]
    public async Task TimerChangedEvent_RefreshesSelectedOption()
    {
        using var vm = CreateViewModel();
        var peerId = PublicIdentityId.New();
        var channelId = ChannelId.New();
        _conversations.BackingList.Add(new ConversationSummaryModel(
            channelId, peerId, "Bob", ConversationChannelKind.Direct,
            null, "", DateTimeOffset.UtcNow));
        _actionsMock
            .Setup(a => a.GetDirectChannelTimerAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((uint?)300u);

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerId));
        vm.SelectedTimerOption!.Seconds.Should().Be(300u);

        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.ChannelDisappearingTimerChangedEvent(
            channelId, 3600u, DateTimeOffset.UtcNow, _personaId, peerId));

        vm.SelectedTimerOption!.Seconds.Should().Be(3600u,
            "inbound ExpirationTimerUpdate refreshes the combo selection live");
    }

    [Test]
    public void OpenInspector_Group_PersistedTimerAndDescription_Load()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        _groupProfileMock
            .Setup(g => g.GetGroupProfileAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroupProfileReadModel(
                channelId, "Team Title", 3600u, new GroupAvatarState.None(),
                GroupDescription.Create("ops channel").Value,
                new List<GroupMemberReadModel>(),
                RelayEndpoint: null));

        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        vm.Group!.Title.Should().Be("Team Title");
        vm.Group.Description.Should().Be("ops channel");
        vm.DescriptionDraft.Should().Be("ops channel");
        vm.SelectedTimerOption.Should().NotBeNull();
        vm.SelectedTimerOption!.Seconds.Should().Be(3600u);
    }

    [Test]
    public async Task GroupStateChanged_MatchingChannel_ReloadsGroupSurface()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        var title = "Team Title";
        _groupProfileMock
            .Setup(g => g.GetGroupProfileAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new GroupProfileReadModel(
                channelId, title, null, new GroupAvatarState.None(), null,
                new List<GroupMemberReadModel>(), null));

        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));
        vm.Group!.Title.Should().Be("Team Title");

        title = "Renamed Team";
        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.GroupStateChangedApplicationEvent(
            channelId, _personaId, new EpochNumber(2),
            Percolator.Domain.Delivery.Hosting.GroupLedgerMutationKind.ModifyTitle,
            DateTimeOffset.UtcNow));

        vm.Group!.Title.Should().Be("Renamed Team",
            "a locally committed group mutation must refresh the open inspector");
    }

    [Test]
    public async Task GroupStateChanged_OtherChannel_LeavesGroupSurface()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        _groupProfileMock
            .Setup(g => g.GetGroupProfileAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GroupProfileReadModel(
                channelId, "Team Title", null, new GroupAvatarState.None(), null,
                new List<GroupMemberReadModel>(), null));

        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.GroupStateChangedApplicationEvent(
            ChannelId.New(), _personaId, new EpochNumber(2),
            Percolator.Domain.Delivery.Hosting.GroupLedgerMutationKind.ModifyTitle,
            DateTimeOffset.UtcNow));

        vm.Group!.Title.Should().Be("Team Title");
        _groupProfileMock.Verify(
            g => g.GetGroupProfileAsync(channelId, It.IsAny<CancellationToken>()),
            Times.Once,
            "mutations on other channels must not reload the open inspector");
    }

    [Test]
    public void OpenInspector_Group_NonAdmin_HidesAdminControls()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        var bobId = PublicIdentityId.New();
        _groupMembersMock
            .Setup(g => g.GetGroupMembersAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GroupMemberReadModel>
            {
                new(_personaId, ChannelRole.Member, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow)),
                new(bobId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow))
            });

        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        vm.Group!.IsLocalPersonaAdmin.Should().BeFalse();
        vm.Group.Members.Should().OnlyContain(m => !m.CanEvict && !m.CanPromote && !m.CanDemote,
            "non-admin viewers never see admin affordances");
    }

    [Test]
    public void OpenInspector_Group_LastAdmin_DemoteDisabled()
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

        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        var self = vm.Group!.Members.Single(m => m.MemberId == _personaId);
        self.CanDemote.Should().BeTrue();
        self.IsDemoteEnabled.Should().BeFalse("the last remaining admin cannot be demoted");
        self.DemoteDisabledReason.Should().NotBeNullOrEmpty();

        var bob = vm.Group.Members.Single(m => m.MemberId == bobId);
        bob.CanPromote.Should().BeTrue();
        bob.CanDemote.Should().BeFalse();
    }

    [Test]
    public void OpenInspector_Group_TwoAdmins_DemoteEnabled()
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
                new(bobId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow))
            });

        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        vm.Group!.Members.Should().OnlyContain(m => m.CanDemote && m.IsDemoteEnabled,
            "with two admins, either can step down");
    }

    [Test]
    public async Task PromoteMember_PersistsRoleChange()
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

        ChannelRole appliedRole = ChannelRole.Member;
        _actionsMock
            .Setup(a => a.ChangeGroupMemberRoleAsync(
                channelId, _personaId, bobId, It.IsAny<ChannelRole>(), It.IsAny<CancellationToken>()))
            .Callback<ChannelId, PublicIdentityId, PublicIdentityId, ChannelRole, CancellationToken>(
                (_, _, _, role, _) => appliedRole = role)
            .ReturnsAsync(DomainResult.Success());

        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        await vm.PromoteMemberCommand.ExecuteAsync(vm.Group!.Members.Single(m => m.MemberId == bobId));

        appliedRole.Should().Be(ChannelRole.Admin);
        vm.ErrorMessage.Should().BeNull();
    }

    [Test]
    public async Task SaveGroupDescription_PersistsAndUpdatesSurface()
    {
        using var vm = CreateViewModel();
        var channelId = ChannelId.New();
        _conversations.RegisterRelayedConversation(channelId, "Team", PublicIdentityId.New(), isGroup: true);
        _groupMembersMock
            .Setup(g => g.GetGroupMembersAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<GroupMemberReadModel>
            {
                new(_personaId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, DateTimeOffset.UtcNow))
            });
        _actionsMock
            .Setup(a => a.SetGroupDescriptionAsync(
                channelId, _personaId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DomainResult.Success());

        _navigation.OpenInspector(new InspectorTarget(
            InspectorTargetKind.Group, new PublicIdentityId(channelId.Value)));

        vm.DescriptionDraft = "weekly sync notes";
        await vm.SaveGroupDescriptionCommand.ExecuteAsync(null);

        vm.Group!.Description.Should().Be("weekly sync notes");
        vm.ErrorMessage.Should().BeNull();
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
            channelId, peerId, "Bob", ConversationChannelKind.Direct,
            null, "", DateTimeOffset.UtcNow));

        var muteApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _muteMock
            .Setup(m => m.SetMuteAsync(
                _personaId, channelId, MuteDurationPreset.Always,
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Callback(() => muteApplied.TrySetResult())
            .Returns(Task.CompletedTask);

        _navigation.OpenInspector(new InspectorTarget(InspectorTargetKind.DirectPeer, peerId));
        vm.SelectedMutePreset = MuteDurationPreset.Always;

        await muteApplied.Task.WaitAsync(TimeSpan.FromSeconds(5));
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
