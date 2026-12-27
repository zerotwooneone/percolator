namespace Percolator.Apps.Chat.Tests.Features.Messaging;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Application.Connections.Events;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Tests.TestDoubles;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;

[TestFixture]
public sealed class SafetyNumberNoticeServiceTests
{
    private InMemoryChannelRepository _channelRepo = null!;
    private InMemoryChatMessageRepository _chatRepo = null!;
    private StubEventBus _eventBus = null!;
    private RecordingEventPublisher _publisher = null!;
    private FakeDateTimeProvider _domainTime = null!;

    [SetUp]
    public void SetUp()
    {
        _channelRepo = new InMemoryChannelRepository();
        _chatRepo = new InMemoryChatMessageRepository();
        _eventBus = new StubEventBus();
        _publisher = new RecordingEventPublisher();
        _domainTime = new FakeDateTimeProvider(DateTimeOffset.UtcNow);
    }

    private SafetyNumberNoticeService CreateService() => new(
        _eventBus, _publisher, _channelRepo, _chatRepo, TimeProvider.System);

    [Test]
    public async Task KeyRotation_InsertsNoticeIntoMatchingDirectChannel()
    {
        using var service = CreateService();
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();
        var otherPeer = PublicIdentityId.New();

        var affected = ChatTestFactory.CreateDirectChannel(_domainTime, ownerId: ownerId, peerId: peerId);
        var unaffected = ChatTestFactory.CreateDirectChannel(_domainTime, ownerId: ownerId, peerId: otherPeer);
        await _channelRepo.SaveDirectAsync(affected);
        await _channelRepo.SaveDirectAsync(unaffected);

        await _eventBus.RaiseAsync(new PeerIdentityKeyChangedEvent(
            ownerId, peerId, DateTimeOffset.UtcNow));

        var affectedMessages = await _chatRepo.GetByChannelIdAsync(affected.Id);
        affectedMessages.Should().HaveCount(1);
        affectedMessages[0].AuthorId.Should().Be(peerId);
        affectedMessages[0].Content.Should().Be(SafetyNumberNoticeService.NoticeContent);

        var unaffectedMessages = await _chatRepo.GetByChannelIdAsync(unaffected.Id);
        unaffectedMessages.Should().BeEmpty();

        _publisher.PublishedEvents.OfType<ChannelPayloadAppendedEvent>()
            .Should().ContainSingle(e => e.ChannelId == affected.Id);
    }

    [Test]
    public async Task KeyRotation_InsertsNoticeIntoGroupContainingMember()
    {
        using var service = CreateService();
        var ownerId = PublicIdentityId.New();
        var rotatedMember = PublicIdentityId.New();
        var unrelatedMember = PublicIdentityId.New();

        var groupWithMember = ChatTestFactory.CreateGroupChannel(
            _domainTime, creatorId: ownerId, activeMembers: new[] { rotatedMember });
        var groupWithout = ChatTestFactory.CreateGroupChannel(
            _domainTime, creatorId: ownerId, activeMembers: new[] { unrelatedMember });
        await _channelRepo.SaveGroupAsync(groupWithMember);
        await _channelRepo.SaveGroupAsync(groupWithout);

        await _eventBus.RaiseAsync(new PeerIdentityKeyChangedEvent(
            ownerId, rotatedMember, DateTimeOffset.UtcNow));

        var messages = await _chatRepo.GetByChannelIdAsync(groupWithMember.Id);
        messages.Should().HaveCount(1);
        var emptyMessages = await _chatRepo.GetByChannelIdAsync(groupWithout.Id);
        emptyMessages.Should().BeEmpty();
    }

    [Test]
    public async Task KeyRotation_NoAffectedChannels_InsertsNothing()
    {
        using var service = CreateService();

        await _eventBus.RaiseAsync(new PeerIdentityKeyChangedEvent(
            PublicIdentityId.New(), PublicIdentityId.New(), DateTimeOffset.UtcNow));

        _publisher.PublishedEvents.Should().BeEmpty();
    }

    /// <summary>Minimal in-memory event bus double: stores subscribers, raises on demand.</summary>
    private sealed class StubEventBus : IEventBus
    {
        private readonly List<object> _handlers = new();

        public List<IApplicationEvent> Published { get; } = new();

        public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler)
            where TEvent : IApplicationEvent
        {
            _handlers.Add(handler);
            return new NoopDisposable();
        }

        public IDisposable RegisterFaultHandler(Action<EventDispatchError> handler) => new NoopDisposable();

        public ValueTask PublishAsync<TEvent>(TEvent applicationEvent, CancellationToken cancellationToken = default)
            where TEvent : IApplicationEvent
        {
            Published.Add(applicationEvent);
            return ValueTask.CompletedTask;
        }

        public async Task RaiseAsync<TEvent>(TEvent evt) where TEvent : IApplicationEvent
        {
            foreach (var h in _handlers.OfType<Func<TEvent, CancellationToken, ValueTask>>())
            {
                await h(evt, CancellationToken.None);
            }
        }

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose() { }
        }
    }
}
