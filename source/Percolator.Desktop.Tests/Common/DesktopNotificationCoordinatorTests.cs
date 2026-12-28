// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Common;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Common.Navigation;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Infrastructure.Events;
using Percolator.PluginSdk.Events;
using R3;

[TestFixture]
public sealed class DesktopNotificationCoordinatorTests
{
    private InMemoryEventBus _eventBus = null!;
    private FakeConversationListQueryService _queryService = null!;
    private Mock<IConversationMuteStateService> _muteMock = null!;
    private Mock<ICurrentPersonaService> _personaMock = null!;
    private ShellNavigationStateService _navigation = null!;
    private RecordingNotificationBridge _bridge = null!;
    private DesktopNotificationCoordinator _coordinator = null!;

    private PublicIdentityId _owner;
    private PublicIdentityId _sender;
    private ChannelId _channelId;

    private sealed class FakeConversationListQueryService : IConversationListQueryService
    {
        public List<ConversationSummaryReadModel> Conversations { get; } = new();

        public Task<IReadOnlyList<ConversationSummaryReadModel>> GetConversationsAsync(
            PublicIdentityId currentUserId, ulong currentTimestampMs, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ConversationSummaryReadModel>>(Conversations);

        public Task<ConversationSummaryReadModel?> GetDirectChannelByPeerAsync(
            PublicIdentityId currentUserId, PublicIdentityId peerId, ulong currentTimestampMs,
            CancellationToken ct = default) =>
            Task.FromResult(Conversations.FirstOrDefault(c => c.RemotePeerId == peerId));
    }

    private sealed class RecordingNotificationBridge : IPlatformNotificationBridge
    {
        public List<(string Title, string Body, PublicIdentityId PersonaId, PublicIdentityId? RelayId, ChannelId ChannelId)> Calls { get; } = new();

        public Task ShowMessageNotificationAsync(
            string title, string body, PublicIdentityId personaId, PublicIdentityId? relayId,
            ChannelId channelId, CancellationToken ct = default)
        {
            Calls.Add((title, body, personaId, relayId, channelId));
            return Task.CompletedTask;
        }
    }

    [SetUp]
    public void SetUp()
    {
        _eventBus = new InMemoryEventBus(NullLogger<InMemoryEventBus>.Instance);
        _queryService = new FakeConversationListQueryService();
        _muteMock = new Mock<IConversationMuteStateService>();
        _personaMock = new Mock<ICurrentPersonaService>();
        _navigation = new ShellNavigationStateService(_eventBus, NullLogger<ShellNavigationStateService>.Instance);
        _bridge = new RecordingNotificationBridge();
        _coordinator = new DesktopNotificationCoordinator(
            _eventBus,
            _queryService,
            _muteMock.Object,
            _personaMock.Object,
            _navigation,
            _bridge,
            TimeProvider.System,
            NullLogger<DesktopNotificationCoordinator>.Instance);

        _owner = PublicIdentityId.New();
        _sender = PublicIdentityId.New();
        _channelId = ChannelId.New();
    }

    [TearDown]
    public async Task TearDown()
    {
        await _coordinator.StopAsync(CancellationToken.None);
        _navigation.Dispose();
        await _eventBus.DisposeAsync();
    }

    private ConversationSummaryReadModel ActiveConversation(PublicIdentityId? relayId = null) =>
        new(
            _channelId,
            ConversationChannelKind.Direct,
            _sender,
            "Bob",
            "",
            0,
            0,
            null,
            false,
            null,
            relayId);

    private async Task PublishAsync(PublicIdentityId owner, PublicIdentityId sender)
    {
        await _coordinator.StartAsync(CancellationToken.None);
        await _eventBus.PublishAsync(
            new ChannelPayloadAppendedEvent(_channelId, PayloadId.New(), DateTimeOffset.UtcNow, owner, sender));
    }

    [Test]
    public async Task Notify_ForwardsConversationToBridge()
    {
        var relayId = PublicIdentityId.New();
        _queryService.Conversations.Add(ActiveConversation(relayId));

        await PublishAsync(_owner, _sender);

        _bridge.Calls.Should().ContainSingle();
        var call = _bridge.Calls[0];
        call.Title.Should().Be("Bob");
        call.Body.Should().Be("New encrypted message");
        call.PersonaId.Should().Be(_owner);
        call.RelayId.Should().Be(relayId);
        call.ChannelId.Should().Be(_channelId);
    }

    [Test]
    public async Task OwnOutboundMessage_NeverNotifies()
    {
        _queryService.Conversations.Add(ActiveConversation());

        await PublishAsync(_owner, _owner);

        _bridge.Calls.Should().BeEmpty();
    }

    [Test]
    public async Task MissingOwnerContext_NeverNotifies()
    {
        _queryService.Conversations.Add(ActiveConversation());

        await PublishAsync(default, _sender);

        _bridge.Calls.Should().BeEmpty();
    }

    [Test]
    public async Task PendingAcceptanceConversation_NeverNotifies()
    {
        _queryService.Conversations.Add(ActiveConversation() with { IsPendingAcceptance = true });

        await PublishAsync(_owner, _sender);

        _bridge.Calls.Should().BeEmpty();
    }

    [Test]
    public async Task UnknownConversation_NeverNotifies()
    {
        // No conversation rows — quarantined 1:1 request stays silent.
        await PublishAsync(_owner, _sender);

        _bridge.Calls.Should().BeEmpty();
    }

    [Test]
    public async Task MutedConversation_NeverNotifies()
    {
        _queryService.Conversations.Add(ActiveConversation());
        _muteMock
            .Setup(m => m.IsMutedAsync(_owner, _channelId, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await PublishAsync(_owner, _sender);

        _bridge.Calls.Should().BeEmpty();
    }

    [Test]
    public async Task OtherPersonaConversation_StillNotifies()
    {
        // Owner differs from the active persona — the suppress-toast gate only applies
        // when the event's persona is the focused one AND that conversation is selected.
        _personaMock.Setup(p => p.CurrentPersona)
            .Returns(new ActivePersonaModel(PublicIdentityId.New(), "Alice"));
        _queryService.Conversations.Add(ActiveConversation());

        await PublishAsync(_owner, _sender);

        _bridge.Calls.Should().ContainSingle();
    }

    [Test]
    public async Task StopAsync_Unsubscribes()
    {
        _queryService.Conversations.Add(ActiveConversation());

        await _coordinator.StartAsync(CancellationToken.None);
        await _coordinator.StopAsync(CancellationToken.None);
        await _eventBus.PublishAsync(
            new ChannelPayloadAppendedEvent(_channelId, PayloadId.New(), DateTimeOffset.UtcNow, _owner, _sender));

        _bridge.Calls.Should().BeEmpty();
    }
}
