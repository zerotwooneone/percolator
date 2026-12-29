using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using Percolator.Application.Hosting;
using Percolator.Relay.Adapters.Hosting;

namespace Percolator.Relay.Tests.Adapters.Hosting;

[TestFixture]
public sealed class RelayOpsSummaryLoggerTests
{
    // The privacy whitelist: exactly the RelayOpsSnapshot aggregate field names.
    private static readonly string[] WhitelistedAggregateKeys =
    [
        nameof(RelayOpsSnapshot.ActivePipeCount),
        nameof(RelayOpsSnapshot.PendingPipeCount),
        nameof(RelayOpsSnapshot.ActiveSwarmCount),
        nameof(RelayOpsSnapshot.NotificationSubscriberCount),
        nameof(RelayOpsSnapshot.QueuedEnvelopeTotal),
        nameof(RelayOpsSnapshot.DroppedLivePushCount),
        nameof(RelayOpsSnapshot.RateLimitedDropCount),
        nameof(RelayOpsSnapshot.DbPoolWaitCount),
    ];

    [Test]
    public void EmitSummary_LogsOnlyWhitelistedAggregateKeys_WithSnapshotValues()
    {
        var snapshot = new RelayOpsSnapshot(
            ActivePipeCount: 7,
            PendingPipeCount: 2,
            ActiveSwarmCount: 5,
            NotificationSubscriberCount: 11,
            QueuedEnvelopeTotal: 101L,
            DroppedLivePushCount: 3L,
            RateLimitedDropCount: 4L,
            DbPoolWaitCount: 9L);
        var port = new RecordingSnapshotPort(snapshot);
        var logger = new RecordingLogger();
        var sut = new RelayOpsSummaryLogger(port, TimeProvider.System, logger, TimeSpan.FromMinutes(5));

        sut.EmitSummary();

        port.CaptureCount.Should().Be(1);
        logger.LastLevel.Should().Be(LogLevel.Information);
        logger.LastState.Should().NotBeNull();
        IReadOnlyList<KeyValuePair<string, object?>> state = logger.LastState!;
        state.Should().HaveCount(WhitelistedAggregateKeys.Length);
        state.Select(kvp => kvp.Key).Should().BeEquivalentTo(WhitelistedAggregateKeys);
        state.Single(kvp => kvp.Key == nameof(RelayOpsSnapshot.ActivePipeCount)).Value.Should().Be(7);
        state.Single(kvp => kvp.Key == nameof(RelayOpsSnapshot.QueuedEnvelopeTotal)).Value.Should().Be(101L);
        state.Single(kvp => kvp.Key == nameof(RelayOpsSnapshot.DbPoolWaitCount)).Value.Should().Be(9L);
    }

    [Test]
    public void Ctor_DependsOnSnapshotLoggerAndIntervalOnly_NoDatabasePorts()
    {
        typeof(RelayOpsSummaryLogger)
            .GetConstructors()
            .Should()
            .ContainSingle()
            .Which.GetParameters()
            .Select(p => p.ParameterType)
            .Should()
            .BeEquivalentTo(new[]
            {
                typeof(IRelayOpsSnapshot),
                typeof(TimeProvider),
                typeof(ILogger<RelayOpsSummaryLogger>),
                typeof(TimeSpan),
            });
    }

    private sealed class RecordingSnapshotPort : IRelayOpsSnapshot
    {
        private readonly RelayOpsSnapshot _snapshot;

        public RecordingSnapshotPort(RelayOpsSnapshot snapshot)
        {
            _snapshot = snapshot;
        }

        public int CaptureCount { get; private set; }

        public RelayOpsSnapshot Capture()
        {
            CaptureCount++;
            return _snapshot;
        }
    }

    private sealed class RecordingLogger : ILogger<RelayOpsSummaryLogger>
    {
        public LogLevel? LastLevel { get; private set; }
        public IReadOnlyList<KeyValuePair<string, object?>>? LastState { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            LastLevel = logLevel;
            LastState = state as IReadOnlyList<KeyValuePair<string, object?>>;
        }
    }
}
