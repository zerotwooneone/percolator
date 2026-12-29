using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Percolator.Application.Hosting;

namespace Percolator.Relay.Adapters.Hosting;

/// <summary>
/// Periodic structured log of the <see cref="IRelayOpsSnapshot"/> aggregate
/// counters — the host's only observability surface (§3.8 H-6). Emits exactly
/// the whitelisted <see cref="RelayOpsSnapshot"/> field names as structured
/// state keys; the contract permits zero per-identity, per-mailbox, per-swarm,
/// or per-IP dimensions, and the snapshot itself is in-memory counters only —
/// never a query against hot tables.
/// </summary>
internal sealed class RelayOpsSummaryLogger : BackgroundService
{
    private static readonly EventId SummaryEventId = new(1, "RelayOpsSummary");

    private readonly IRelayOpsSnapshot _snapshot;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RelayOpsSummaryLogger> _logger;
    private readonly TimeSpan _interval;

    public RelayOpsSummaryLogger(
        IRelayOpsSnapshot snapshot,
        TimeProvider timeProvider,
        ILogger<RelayOpsSummaryLogger> logger,
        TimeSpan interval)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        _snapshot = snapshot;
        _timeProvider = timeProvider;
        _logger = logger;
        _interval = interval;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                EmitSummary();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Relay ops summary capture failed; continuing on the configured interval.");
            }

            try
            {
                await Task.Delay(_interval, _timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Captures the current snapshot and emits one structured summary event whose
    /// state is the whitelisted aggregate counter keys — nothing else is logged.
    /// </summary>
    internal void EmitSummary()
    {
        RelayOpsSnapshot snapshot = _snapshot.Capture();

        IReadOnlyList<KeyValuePair<string, object?>> state = new KeyValuePair<string, object?>[]
        {
            new(nameof(RelayOpsSnapshot.ActivePipeCount), snapshot.ActivePipeCount),
            new(nameof(RelayOpsSnapshot.PendingPipeCount), snapshot.PendingPipeCount),
            new(nameof(RelayOpsSnapshot.ActiveSwarmCount), snapshot.ActiveSwarmCount),
            new(nameof(RelayOpsSnapshot.NotificationSubscriberCount), snapshot.NotificationSubscriberCount),
            new(nameof(RelayOpsSnapshot.QueuedEnvelopeTotal), snapshot.QueuedEnvelopeTotal),
            new(nameof(RelayOpsSnapshot.DroppedLivePushCount), snapshot.DroppedLivePushCount),
            new(nameof(RelayOpsSnapshot.RateLimitedDropCount), snapshot.RateLimitedDropCount),
            new(nameof(RelayOpsSnapshot.DbPoolWaitCount), snapshot.DbPoolWaitCount),
        };

        _logger.Log(LogLevel.Information, SummaryEventId, state, exception: null, formatter: FormatSummary);
    }

    private static string FormatSummary(IReadOnlyList<KeyValuePair<string, object?>> state, Exception? _) =>
        string.Join(' ', state.Select(kvp => $"{kvp.Key}={kvp.Value}"));
}
