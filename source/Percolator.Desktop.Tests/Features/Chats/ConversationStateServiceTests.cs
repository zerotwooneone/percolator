// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;
using Percolator.Application.Channels.Events;
using Percolator.Application.Invitations;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.Services;
using Percolator.Desktop.Tests.Features.Transports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using R3;

[TestFixture]
public sealed class ConversationStateServiceTests
{
    private Mock<IConversationListQueryService> _conversationQueryMock = null!;
    private Mock<IRelayStateService> _relayStateMock = null!;
    private Mock<ICurrentPersonaService> _currentPersonaMock = null!;
    private Mock<IPeerProfileQueryService> _peerProfileQueryMock = null!;
    private Mock<IPersonaAvatarCache> _avatarCacheMock = null!;
    private Mock<IGroupAvatarCache> _groupAvatarCacheMock = null!;
    private Mock<IConversationMuteStateService> _muteStateMock = null!;
    private Mock<IConversationPinStateService> _pinStateMock = null!;
    private Subject<ConversationMuteChanged> _muteChanged = null!;
    private Subject<ConversationPinChanged> _pinChanged = null!;
    private ServiceProvider _serviceProvider = null!;
    private Subject<ActivePersonaModel?> _currentPersonaChanged = null!;
    private Percolator.Infrastructure.Events.InMemoryEventBus _eventBus = null!;
    private FakeTimeProvider _timeProvider = null!;

    private PublicIdentityId _personaId;
    private ActivePersonaModel _personaModel = null!;
    private PublicIdentityId _peerId;
    private PublicIdentityId _relayId;
    private ChannelId _pendingChannelId;

    [SetUp]
    public void SetUp()
    {
        _conversationQueryMock = new Mock<IConversationListQueryService>();
        _relayStateMock = new Mock<IRelayStateService>();
        _currentPersonaMock = new Mock<ICurrentPersonaService>();
        _peerProfileQueryMock = new Mock<IPeerProfileQueryService>();
        _avatarCacheMock = new Mock<IPersonaAvatarCache>();
        _groupAvatarCacheMock = new Mock<IGroupAvatarCache>();
        _groupAvatarCacheMock
            .Setup(c => c.GetAvatarAsync(
                It.IsAny<ChannelId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((byte[]?)null);
        _muteStateMock = new Mock<IConversationMuteStateService>();
        _muteChanged = new Subject<ConversationMuteChanged>();
        _muteStateMock
            .SetupGet(m => m.ConversationMuteChanged)
            .Returns(_muteChanged);
        _muteStateMock
            .Setup(m => m.IsMutedAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<ChannelId>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _pinStateMock = new Mock<IConversationPinStateService>();
        _pinChanged = new Subject<ConversationPinChanged>();
        _pinStateMock
            .SetupGet(p => p.ConversationPinChanged)
            .Returns(_pinChanged);
        _pinStateMock
            .Setup(p => p.GetPinnedChannelsAsync(
                It.IsAny<PublicIdentityId>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<ChannelId>());
        _serviceProvider = new ServiceCollection()
            .AddSingleton(_peerProfileQueryMock.Object)
            .BuildServiceProvider();
        _currentPersonaChanged = new Subject<ActivePersonaModel?>();
        _eventBus = new Percolator.Infrastructure.Events.InMemoryEventBus(NullLogger<Percolator.Infrastructure.Events.InMemoryEventBus>.Instance);
        _timeProvider = new FakeTimeProvider(DateTimeOffset.UtcNow);

        _personaId = PublicIdentityId.New();
        _personaModel = new ActivePersonaModel(_personaId, "Alice");
        _peerId = PublicIdentityId.New();
        _relayId = PublicIdentityId.New();

        _currentPersonaMock.SetupGet(p => p.CurrentPersona).Returns(_personaModel);
        _currentPersonaMock.SetupGet(p => p.CurrentPersonaChanged).Returns(_currentPersonaChanged);

        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(It.IsAny<PublicIdentityId>(), It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ConversationSummaryReadModel>());

        _peerProfileQueryMock
            .Setup(q => q.GetProfilesAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<IEnumerable<PublicIdentityId>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<PublicIdentityId, PeerProfileReadModel>());

        _avatarCacheMock
            .Setup(c => c.GetPeerAvatarAsync(
                It.IsAny<PublicIdentityId>(), It.IsAny<PublicIdentityId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((byte[]?)null);

        _pendingChannelId = ChannelId.DeterministicForDirect(_personaId, _peerId, _relayId);
    }

    [TearDown]
    public void TearDown()
    {
        _currentPersonaChanged.Dispose();
        _muteChanged.Dispose();
        _pinChanged.Dispose();
        _eventBus.Dispose();
        _serviceProvider.Dispose();
    }

    private ConversationStateService CreateService()
    {
        return new ConversationStateService(
            _conversationQueryMock.Object,
            _relayStateMock.Object,
            _currentPersonaMock.Object,
            _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            _avatarCacheMock.Object,
            _groupAvatarCacheMock.Object,
            _muteStateMock.Object,
            _pinStateMock.Object,
            _eventBus,
            NullLogger<ConversationStateService>.Instance,
            _timeProvider);
    }

    [Test]
    public void Constructor_WithNullDependencies_ThrowsArgumentNullException()
    {
        var logger = NullLogger<ConversationStateService>.Instance;

        var scopeFactory = _serviceProvider.GetRequiredService<IServiceScopeFactory>();
        var avatarCache = _avatarCacheMock.Object;
        var groupAvatarCache = _groupAvatarCacheMock.Object;
        var muteState = _muteStateMock.Object;
        var pinState = _pinStateMock.Object;

        Action act1 = () => new ConversationStateService(null!, _relayStateMock.Object, _currentPersonaMock.Object, scopeFactory, avatarCache, groupAvatarCache, muteState, pinState, _eventBus, logger, _timeProvider);
        Action act2 = () => new ConversationStateService(_conversationQueryMock.Object, null!, _currentPersonaMock.Object, scopeFactory, avatarCache, groupAvatarCache, muteState, pinState, _eventBus, logger, _timeProvider);
        Action act4 = () => new ConversationStateService(_conversationQueryMock.Object, _relayStateMock.Object, null!, scopeFactory, avatarCache, groupAvatarCache, muteState, pinState, _eventBus, logger, _timeProvider);
        Action act5 = () => new ConversationStateService(_conversationQueryMock.Object, _relayStateMock.Object, _currentPersonaMock.Object, null!, avatarCache, groupAvatarCache, muteState, pinState, _eventBus, logger, _timeProvider);
        Action act6 = () => new ConversationStateService(_conversationQueryMock.Object, _relayStateMock.Object, _currentPersonaMock.Object, scopeFactory, null!, groupAvatarCache, muteState, pinState, _eventBus, logger, _timeProvider);
        Action act7 = () => new ConversationStateService(_conversationQueryMock.Object, _relayStateMock.Object, _currentPersonaMock.Object, scopeFactory, avatarCache, null!, muteState, pinState, _eventBus, logger, _timeProvider);
        Action act8 = () => new ConversationStateService(_conversationQueryMock.Object, _relayStateMock.Object, _currentPersonaMock.Object, scopeFactory, avatarCache, groupAvatarCache, muteState, pinState, null!, logger, _timeProvider);
        Action act9 = () => new ConversationStateService(_conversationQueryMock.Object, _relayStateMock.Object, _currentPersonaMock.Object, scopeFactory, avatarCache, groupAvatarCache, muteState, pinState, _eventBus, logger, null!);
        Action act10 = () => new ConversationStateService(_conversationQueryMock.Object, _relayStateMock.Object, _currentPersonaMock.Object, scopeFactory, avatarCache, null!, muteState, pinState, _eventBus, logger, _timeProvider);
        Action act11 = () => new ConversationStateService(_conversationQueryMock.Object, _relayStateMock.Object, _currentPersonaMock.Object, scopeFactory, avatarCache, groupAvatarCache, null!, pinState, _eventBus, logger, _timeProvider);
        Action act12 = () => new ConversationStateService(_conversationQueryMock.Object, _relayStateMock.Object, _currentPersonaMock.Object, scopeFactory, avatarCache, groupAvatarCache, muteState, null!, _eventBus, logger, _timeProvider);

        act1.Should().Throw<ArgumentNullException>();
        act2.Should().Throw<ArgumentNullException>();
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
    public async Task LoadConversationsForPersonaAsync_PopulatesConversationsFromQueryServices()
    {
        var channelId = ChannelId.New();
        var convRead = new ConversationSummaryReadModel(
            channelId,
            ConversationChannelKind.Direct,
            _peerId,
            "Bob Chat",
            "Hey Alice",
            (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
            2,
            _peerId,
            IsPendingAcceptance: false,
            RelayEndpoint: null,
            RelayIdentityId: null);

        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ConversationSummaryReadModel> { convRead });

        // Null persona suppresses the ctor's auto-load so exactly one unread push occurs.
        _currentPersonaMock.SetupGet(p => p.CurrentPersona).Returns((ActivePersonaModel?)null);
        using var service = CreateService();
        await service.LoadConversationsForPersonaAsync(_personaId);

        service.Conversations.Should().ContainSingle();
        var conv = service.Conversations.First();
        conv.ConversationId.Should().Be(channelId);
        conv.DisplayName.Should().Be("Bob Chat");
        conv.LastMessageSnippet.Should().Be("Hey Alice");
        conv.UnreadCount.Should().Be(2);
        conv.IsPendingOutbound.Should().BeFalse();
        conv.DeliveryStatus.Should().Be(ConversationDeliveryStatus.Connected);
    }

    [Test]
    public async Task LoadConversationsForPersonaAsync_GroupConversation_SeedsAvatarFromGroupAvatarCache()
    {
        var channelId = ChannelId.New();
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        var convRead = new ConversationSummaryReadModel(
            channelId,
            ConversationChannelKind.Group,
            RemotePeerId: null,
            "Team Chat",
            "hello",
            (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
            0,
            LastAuthorId: null,
            IsPendingAcceptance: false,
            RelayEndpoint: null,
            RelayIdentityId: null,
            AvatarHash: "abc123");

        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ConversationSummaryReadModel> { convRead });
        _groupAvatarCacheMock
            .Setup(c => c.GetAvatarAsync(channelId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(png);

        _currentPersonaMock.SetupGet(p => p.CurrentPersona).Returns((ActivePersonaModel?)null);
        using var service = CreateService();
        await service.LoadConversationsForPersonaAsync(_personaId);

        var conv = service.Conversations.Should().ContainSingle().Subject;
        conv.Kind.Should().Be(ConversationChannelKind.Group);
        conv.AvatarBytes.Should().Equal(png);
        _groupAvatarCacheMock.Verify(
            c => c.GetAvatarAsync(channelId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Test]
    public async Task LoadConversationsForPersonaAsync_MutedChannel_SetsIsMuted()
    {
        var channelId = ChannelId.New();
        var convRead = new ConversationSummaryReadModel(
            channelId,
            ConversationChannelKind.Direct,
            _peerId,
            "Bob Chat",
            "Hey Alice",
            (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
            0,
            _peerId,
            IsPendingAcceptance: false,
            RelayEndpoint: null,
            RelayIdentityId: null);

        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ConversationSummaryReadModel> { convRead });
        _muteStateMock
            .Setup(m => m.IsMutedAsync(_personaId, channelId, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _currentPersonaMock.SetupGet(p => p.CurrentPersona).Returns((ActivePersonaModel?)null);
        using var service = CreateService();
        await service.LoadConversationsForPersonaAsync(_personaId);

        service.Conversations.Should().ContainSingle().Which.IsMuted.Should().BeTrue();
    }

    [Test]
    public async Task ConversationMuteChanged_FlipsIsMutedOnLiveModel()
    {
        var channelId = ChannelId.New();
        var convRead = new ConversationSummaryReadModel(
            channelId,
            ConversationChannelKind.Direct,
            _peerId,
            "Bob Chat",
            "Hey Alice",
            (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
            0,
            _peerId,
            IsPendingAcceptance: false,
            RelayEndpoint: null,
            RelayIdentityId: null);

        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ConversationSummaryReadModel> { convRead });

        _currentPersonaMock.SetupGet(p => p.CurrentPersona).Returns(_personaModel);
        using var service = CreateService();
        await service.LoadConversationsForPersonaAsync(_personaId);

        var conv = service.Conversations.Should().ContainSingle().Subject;
        conv.IsMuted.Should().BeFalse();

        // ConversationMuteChanged fires after SetMuteAsync persists — the stub must
        // reflect the new persisted value before each event so the follow-up reload
        // converges on it instead of reverting the instant flip.
        _muteStateMock
            .Setup(m => m.IsMutedAsync(
                _personaId, channelId, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _muteChanged.OnNext(new ConversationMuteChanged(
            _personaId, channelId, ConversationMuteState.Always.Instance));
        conv.IsMuted.Should().BeTrue();

        _muteStateMock
            .Setup(m => m.IsMutedAsync(
                _personaId, channelId, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _muteChanged.OnNext(new ConversationMuteChanged(
            _personaId, channelId, ConversationMuteState.Off.Instance));
        conv.IsMuted.Should().BeFalse();

        _muteStateMock
            .Setup(m => m.IsMutedAsync(
                It.IsAny<PublicIdentityId>(), channelId, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _muteChanged.OnNext(new ConversationMuteChanged(
            PublicIdentityId.New(), channelId, ConversationMuteState.Always.Instance));
        conv.IsMuted.Should().BeFalse("mute changes for other personas must not touch this session's models");
    }

    [Test]
    public async Task LoadConversationsForPersonaAsync_WhenPendingAcceptance_MapsPendingDeliveryStatus()
    {
        var channelId = ChannelId.New();
        var convRead = new ConversationSummaryReadModel(
            channelId,
            ConversationChannelKind.Direct,
            _peerId,
            "Bob Chat",
            "Handshake request",
            (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
            0,
            _peerId,
            IsPendingAcceptance: true,
            RelayEndpoint: null,
            RelayIdentityId: null);

        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ConversationSummaryReadModel> { convRead });

        // Null persona suppresses the ctor's auto-load so exactly one unread push occurs.
        _currentPersonaMock.SetupGet(p => p.CurrentPersona).Returns((ActivePersonaModel?)null);
        using var service = CreateService();
        await service.LoadConversationsForPersonaAsync(_personaId);

        service.Conversations.Should().ContainSingle();
        var conv = service.Conversations.First();
        conv.DeliveryStatus.Should().Be(ConversationDeliveryStatus.Pending);
    }

    [Test]
    public async Task DirectChannelActivatedEvent_TransitionsPendingConversationToConnected()
    {
        // Suppress the ctor's fire-and-forget load so this test's loads are deterministic.
        _currentPersonaMock.SetupGet(p => p.CurrentPersona).Returns((ActivePersonaModel?)null);
        // The persisted PendingAcceptance channel surfaces as a pending row via the
        // query service — no volatile staging row exists anymore.
        var channelId = _pendingChannelId;
        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ConversationSummaryReadModel>
            {
                new(channelId,
                    ConversationChannelKind.Direct,
                    _peerId,
                    "Bob Offline",
                    "Waiting for peer to accept connection request.",
                    (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
                    0,
                    _peerId,
                    IsPendingAcceptance: true,
                    RelayEndpoint: "127.0.0.1:5100",
                    RelayIdentityId: _relayId)
            });
        using var service = CreateService();
        await service.LoadConversationsForPersonaAsync(_personaId);

        var pending = service.Conversations.Should().ContainSingle().Subject;
        pending.IsPendingOutbound.Should().BeTrue();
        pending.DeliveryStatus.Should().Be(ConversationDeliveryStatus.Pending);

        // Once the channel activates it is persisted, so the post-event reload surfaces
        // it through the query service rather than the staged pending placeholder.
        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ConversationSummaryReadModel>
            {
                new(channelId,
                    ConversationChannelKind.Direct,
                    _peerId,
                    "Bob Offline",
                    "Connected.",
                    (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
                    0,
                    _peerId,
                    IsPendingAcceptance: false,
                    RelayEndpoint: "127.0.0.1:5100",
                    RelayIdentityId: _relayId)
            });

        await _eventBus.PublishAsync(new DirectChannelActivatedEvent
        {
            ChannelId = channelId,
            OwnerIdentityId = _personaId,
            RemotePeerId = _peerId,
            RelayEndpoint = RelayEndpoint.Parse("127.0.0.1:5100")
        });

        service.Conversations.Should().ContainSingle();
        var conv = service.Conversations.First();
        conv.PeerOrGroupId.Should().Be(_peerId);
        conv.IsPendingOutbound.Should().BeFalse();
        conv.DeliveryStatus.Should().Be(ConversationDeliveryStatus.Connected);
    }

    [Test]
    public async Task LoadConversationsForPersonaAsync_PushesAggregatedUnreadCountsToRelayState()
    {
        var channelId = ChannelId.New();
        var convRead = new ConversationSummaryReadModel(
            channelId,
            ConversationChannelKind.Direct,
            _peerId,
            "Bob Chat",
            "Hey Alice",
            (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
            3,
            _peerId,
            IsPendingAcceptance: false,
            RelayEndpoint: "127.0.0.1:5100",
            RelayIdentityId: _relayId);

        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ConversationSummaryReadModel> { convRead });

        // Null persona suppresses the ctor's auto-load so exactly one unread push occurs.
        _currentPersonaMock.SetupGet(p => p.CurrentPersona).Returns((ActivePersonaModel?)null);
        using var service = CreateService();
        await service.LoadConversationsForPersonaAsync(_personaId);

        _relayStateMock.Verify(
            s => s.SetRelayUnreadCounts(It.Is<IReadOnlyDictionary<PublicIdentityId, int>>(d =>
                d.Count == 1 && d[_relayId] == 3)),
            Times.Once);
    }

    [Test]
    public void RegisterDirectConversation_AddsNewConversationWhenNotPresent()
    {
        using var service = CreateService();
        var directPeer = PublicIdentityId.New();

        service.RegisterDirectConversation(directPeer, "Charlie Direct");

        service.Conversations.Should().ContainSingle(c => c.PeerOrGroupId == directPeer);
        var conv = service.Conversations.First(c => c.PeerOrGroupId == directPeer);
        conv.DisplayName.Should().Be("Charlie Direct");
        conv.DeliveryStatus.Should().Be(ConversationDeliveryStatus.Connected);
    }

    [Test]
    public async Task EventSubscriber_DirectChannelCreatedEvent_TriggersReload()
    {
        using var service = CreateService();

        var evt = new Percolator.Application.Channels.Events.DirectChannelCreatedEvent
        {
            ChannelId = ChannelId.New(),
            OwnerIdentityId = _personaId,
            RemotePeerId = PublicIdentityId.New(),
            Status = Domain.Channels.Model.DirectChannelStatus.Active
        };

        await _eventBus.PublishAsync(evt);

        _conversationQueryMock.Verify(
            q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()),
            Times.AtLeast(2));
    }

    [Test]
    public async Task EventSubscriber_GroupStateChanged_OwnedByActivePersona_TriggersReload()
    {
        using var service = CreateService();

        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.GroupStateChangedApplicationEvent(
            ChannelId.New(), _personaId, new EpochNumber(1),
            Percolator.Domain.Delivery.Hosting.GroupLedgerMutationKind.ModifyTitle,
            DateTimeOffset.UtcNow));

        _conversationQueryMock.Verify(
            q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()),
            Times.AtLeast(2));
    }

    [Test]
    public async Task EventSubscriber_GroupStateChanged_OtherOwnerOnKnownChannel_TriggersReload()
    {
        using var service = CreateService();
        var channelId = ChannelId.New();
        service.RegisterRelayedConversation(channelId, "Shared Group", PublicIdentityId.New(), isGroup: true);

        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.GroupStateChangedApplicationEvent(
            channelId, PublicIdentityId.New(), new EpochNumber(2),
            Percolator.Domain.Delivery.Hosting.GroupLedgerMutationKind.ModifyAvatar,
            DateTimeOffset.UtcNow));

        _conversationQueryMock.Verify(
            q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()),
            Times.AtLeast(2),
            "a shared group mutated by another local persona still reloads via channel membership");
    }

    [Test]
    public async Task EventSubscriber_GroupStateChanged_OtherOwnerOnUnknownChannel_NoReload()
    {
        using var service = CreateService();

        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.GroupStateChangedApplicationEvent(
            ChannelId.New(), PublicIdentityId.New(), new EpochNumber(2),
            Percolator.Domain.Delivery.Hosting.GroupLedgerMutationKind.ModifyTitle,
            DateTimeOffset.UtcNow));
        _timeProvider.Advance(TimeSpan.FromMilliseconds(100));

        _conversationQueryMock.Verify(
            q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()),
            Times.Once,
            "an event for a channel this persona doesn't know must not reload");
    }

    [Test]
    public async Task EventSubscriber_BurstOfDirectChannelCreatedEvents_CoalescesViaThrottleFirstLast()
    {
        using var service = CreateService();
        // Initial constructor load triggers 1 call.
        _conversationQueryMock.Verify(
            q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()),
            Times.Once);

        for (int i = 0; i < 5; i++)
        {
            await _eventBus.PublishAsync(new DirectChannelCreatedEvent
            {
                ChannelId = ChannelId.New(),
                OwnerIdentityId = _personaId,
                RemotePeerId = PublicIdentityId.New(),
                Status = Domain.Channels.Model.DirectChannelStatus.Active
            });
            _timeProvider.Advance(TimeSpan.FromMilliseconds(5));
        }

        // Leading edge fired once; subsequent burst events are coalesced during 50ms window.
        _conversationQueryMock.Verify(
            q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        // Advancing past 50ms window triggers the single coalesced trailing reload.
        _timeProvider.Advance(TimeSpan.FromMilliseconds(35));

        _conversationQueryMock.Verify(
            q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()),
            Times.Exactly(3));
    }

    [Test]
    public async Task EventSubscriber_SlowInFlightReload_IsCancelledByTrailingSwitchAndPersonaLock()
    {
        var callCount = 0;
        var secondCallTcs = new TaskCompletionSource<IReadOnlyList<ConversationSummaryReadModel>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thirdCallTcs = new TaskCompletionSource<IReadOnlyList<ConversationSummaryReadModel>>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken secondCallToken = default;
        CancellationToken thirdCallToken = default;

        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .Returns((PublicIdentityId _, ulong _, CancellationToken ct) =>
            {
                callCount++;
                if (callCount == 1)
                {
                    return Task.FromResult<IReadOnlyList<ConversationSummaryReadModel>>(Array.Empty<ConversationSummaryReadModel>());
                }

                if (callCount == 2)
                {
                    secondCallToken = ct;
                    return secondCallTcs.Task;
                }

                thirdCallToken = ct;
                return thirdCallTcs.Task;
            });

        using var service = CreateService();

        // Event 1: triggers leading edge reload (call #2, in-flight).
        await _eventBus.PublishAsync(new DirectChannelCreatedEvent
        {
            ChannelId = ChannelId.New(),
            OwnerIdentityId = _personaId,
            RemotePeerId = PublicIdentityId.New(),
            Status = Domain.Channels.Model.DirectChannelStatus.Active
        });

        secondCallToken.CanBeCanceled.Should().BeTrue();
        secondCallToken.IsCancellationRequested.Should().BeFalse();

        // Event 2 inside 50ms window queues trailing reload.
        _timeProvider.Advance(TimeSpan.FromMilliseconds(10));
        await _eventBus.PublishAsync(new DirectChannelCreatedEvent
        {
            ChannelId = ChannelId.New(),
            OwnerIdentityId = _personaId,
            RemotePeerId = PublicIdentityId.New(),
            Status = Domain.Channels.Model.DirectChannelStatus.Active
        });

        // Advancing past 50ms fires trailing emission; AwaitOperation.Switch cancels call #2 and starts call #3.
        _timeProvider.Advance(TimeSpan.FromMilliseconds(50));
        secondCallToken.IsCancellationRequested.Should().BeTrue();
        thirdCallToken.IsCancellationRequested.Should().BeFalse();

        // Locking vault cancels call #3 and prevents stale completion from populating state.
        _currentPersonaChanged.OnNext(null);
        thirdCallToken.IsCancellationRequested.Should().BeTrue();

        thirdCallTcs.SetResult(new[]
        {
            new ConversationSummaryReadModel(
                ChannelId.New(),
                ConversationChannelKind.Direct,
                _peerId,
                "Stale Chat",
                "Should never appear",
                (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
                1,
                _peerId,
                IsPendingAcceptance: false,
                RelayEndpoint: null,
                RelayIdentityId: null)
        });

        service.Conversations.Should().BeEmpty();
    }

    [Test]
    public async Task ChannelMessagesReadEvent_TriggersReload_AndClearsUnreadBadge()
    {
        var channelId = ChannelId.New();
        var unreadCount = 2;
        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new List<ConversationSummaryReadModel>
            {
                new(channelId,
                    ConversationChannelKind.Direct,
                    _peerId,
                    "Bob Chat",
                    "Hey Alice",
                    (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
                    unreadCount,
                    _peerId,
                    IsPendingAcceptance: false,
                    RelayEndpoint: null,
                    RelayIdentityId: null)
            });

        // Null persona suppresses the ctor's auto-load so the sequence is deterministic.
        _currentPersonaMock.SetupGet(p => p.CurrentPersona).Returns((ActivePersonaModel?)null);
        using var service = CreateService();
        await service.LoadConversationsForPersonaAsync(_personaId);
        service.Conversations.Should().ContainSingle();
        service.Conversations.First().UnreadCount.Should().Be(2);

        // MarkAsReadAsync ran — the query now reports zero unread for the channel.
        unreadCount = 0;
        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.ChannelMessagesReadEvent(
            channelId,
            PayloadId.New(),
            _timeProvider.GetUtcNow(),
            _personaId,
            _personaId));

        service.Conversations.First().UnreadCount.Should().Be(0);
    }

    [Test]
    public async Task ChannelMessagesReadEvent_ForOtherOwnerOrUnknownChannel_DoesNotReload()
    {
        var channelId = ChannelId.New();
        _conversationQueryMock
            .Setup(q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ConversationSummaryReadModel>
            {
                new(channelId,
                    ConversationChannelKind.Direct,
                    _peerId,
                    "Bob Chat",
                    "Hey Alice",
                    (ulong)_timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
                    2,
                    _peerId,
                    IsPendingAcceptance: false,
                    RelayEndpoint: null,
                    RelayIdentityId: null)
            });

        _currentPersonaMock.SetupGet(p => p.CurrentPersona).Returns((ActivePersonaModel?)null);
        using var service = CreateService();
        await service.LoadConversationsForPersonaAsync(_personaId);

        // Different owner persona — not ours.
        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.ChannelMessagesReadEvent(
            channelId,
            PayloadId.New(),
            _timeProvider.GetUtcNow(),
            PublicIdentityId.New(),
            PublicIdentityId.New()));

        // Right owner, but a channel absent from the loaded list.
        await _eventBus.PublishAsync(new Percolator.PluginSdk.Events.ChannelMessagesReadEvent(
            ChannelId.New(),
            PayloadId.New(),
            _timeProvider.GetUtcNow(),
            _personaId,
            _personaId));

        _timeProvider.Advance(TimeSpan.FromMilliseconds(200));

        // Only the explicit initial load ran — no event-driven reload (idempotency check).
        _conversationQueryMock.Verify(
            q => q.GetConversationsAsync(_personaId, It.IsAny<ulong>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
