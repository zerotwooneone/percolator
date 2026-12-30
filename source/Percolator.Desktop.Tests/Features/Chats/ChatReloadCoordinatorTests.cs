// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Features.Chats;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NUnit.Framework;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Desktop.Features.Chats.Services;
using Percolator.Domain.Channels.ValueObjects;
using R3;

[TestFixture]
public sealed class ChatReloadCoordinatorTests
{
    private FakeTimeProvider _timeProvider = null!;
    private Mock<IChatMessageQueryService> _queryServiceMock = null!;
    private ChannelId _channelId;
    private ChatReloadCoordinator _coordinator = null!;
    private SynchronizationContext? _previousSyncContext;

    [SetUp]
    public void SetUp()
    {
        _timeProvider = new FakeTimeProvider(DateTimeOffset.UtcNow);
        _queryServiceMock = new Mock<IChatMessageQueryService>();
        _channelId = ChannelId.New();

        _queryServiceMock.Setup(q => q.GetMessagesAsync(
                _channelId,
                It.IsAny<MessagePageCursor?>(),
                It.IsAny<int>(),
                It.IsAny<ulong>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ChatMessageReadModel>());

        _coordinator = new ChatReloadCoordinator(
            _channelId,
            _queryServiceMock.Object,
            _timeProvider,
            NullLogger<ChatReloadCoordinator>.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        _coordinator.Dispose();
        SynchronizationContext.SetSynchronizationContext(_previousSyncContext);
    }

    [Test]
    public void TriggerReload_DebouncesRapidTriggersToSingleQuery()
    {
        var emissions = new List<IReadOnlyList<ChatMessageReadModel>>();
        using var sub = _coordinator.MessagesLoaded.Subscribe(msgs => emissions.Add(msgs));

        // Fire 10 rapid triggers in succession
        for (int i = 0; i < 10; i++)
        {
            _coordinator.TriggerReload();
            _timeProvider.Advance(TimeSpan.FromMilliseconds(5));
        }

        // Before debounce window (50ms of quiet) finishes, no reload has occurred
        emissions.Should().BeEmpty();
        _queryServiceMock.Verify(q => q.GetMessagesAsync(It.IsAny<ChannelId>(), It.IsAny<MessagePageCursor?>(), It.IsAny<int>(), It.IsAny<ulong>(), It.IsAny<CancellationToken>()), Times.Never);

        // Advance past the 50ms debounce window
        _timeProvider.Advance(TimeSpan.FromMilliseconds(60));

        // Should have emitted exactly once
        emissions.Should().HaveCount(1);
        _queryServiceMock.Verify(q => q.GetMessagesAsync(It.IsAny<ChannelId>(), It.IsAny<MessagePageCursor?>(), It.IsAny<int>(), It.IsAny<ulong>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task ReloadImmediateAsync_ExecutesSynchronouslyWithoutDebounceDelay()
    {
        var msgs = await _coordinator.ReloadImmediateAsync();

        msgs.Should().NotBeNull();
        _queryServiceMock.Verify(q => q.GetMessagesAsync(
            _channelId,
            null,
            100,
            It.IsAny<ulong>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task ReloadImmediateAsync_ReturnsOnly_DoesNotEmitOnMessagesLoadedStream()
    {
        // A6: the return value is the single authoritative delivery path — a subscriber on
        // MessagesLoaded must not observe the same batch again (double OnMessagesLoaded bug).
        var emissions = new List<IReadOnlyList<ChatMessageReadModel>>();
        using var sub = _coordinator.MessagesLoaded.Subscribe(msgs => emissions.Add(msgs));

        var msgs = await _coordinator.ReloadImmediateAsync();

        msgs.Should().NotBeNull();
        emissions.Should().BeEmpty();
    }

    [Test]
    public void ReloadImmediateAsync_RunsQueryOffCallingThread_WhenUiContextInstalled()
    {
        // A6: with Avalonia UI affinity on the caller, the SQLite query must hop onto the
        // ThreadPool via OffUiThread (Microsoft.Data.Sqlite *Async APIs are synchronous).
        _previousSyncContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());
        var callerThreadId = Environment.CurrentManagedThreadId;
        var queryThreadId = -1;

        _queryServiceMock.Setup(q => q.GetMessagesAsync(
                _channelId,
                It.IsAny<MessagePageCursor?>(),
                It.IsAny<int>(),
                It.IsAny<ulong>(),
                It.IsAny<CancellationToken>()))
            .Callback(() => queryThreadId = Environment.CurrentManagedThreadId)
            .ReturnsAsync(new List<ChatMessageReadModel>());

        // Awaiting the task posts the continuation to the unpumped headless dispatcher —
        // observe completion synchronously instead (same pattern as OffUiThreadTests).
        _coordinator.ReloadImmediateAsync().GetAwaiter().GetResult();

        queryThreadId.Should().NotBe(-1);
        queryThreadId.Should().NotBe(callerThreadId);
    }

    [Test]
    public void TriggerReload_TriggersSeparatedByDebounceWindow_EmitsEachBatch()
    {
        // Lens-4: post-debounce reloads run sequentially so appended payloads in distinct
        // bursts are never silently dropped — each settled trigger window yields a batch.
        var emissions = new List<IReadOnlyList<ChatMessageReadModel>>();
        using var sub = _coordinator.MessagesLoaded.Subscribe(msgs => emissions.Add(msgs));

        for (int i = 0; i < 3; i++)
        {
            _coordinator.TriggerReload();
            _timeProvider.Advance(TimeSpan.FromMilliseconds(60));
        }

        emissions.Should().HaveCount(3);
    }
}
