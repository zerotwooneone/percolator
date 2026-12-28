using Percolator.Application.Delivery.Events;
using Percolator.PluginSdk.Events;

namespace Percolator.Infrastructure.Maintenance;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Percolator.Domain.Delivery.Ports;

public sealed class RelayQueuedEnvelopePruner : BackgroundService
{
    private readonly IRelayMailboxCapabilityStore _store;
    private readonly IEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _pruneInterval;
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    public RelayQueuedEnvelopePruner(
        IRelayMailboxCapabilityStore store,
        IEventPublisher eventPublisher,
        TimeProvider timeProvider,
        TimeSpan? pruneInterval = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _pruneInterval = pruneInterval ?? TimeSpan.FromHours(1);
    }

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        int totalPurged = await _store.PruneExpiredEnvelopesAsync(_timeProvider.GetUtcNow(), ct).ConfigureAwait(false);

        if (totalPurged > 0)
        {
            await _eventPublisher.PublishAsync(
                new RelayQueuedEnvelopesPrunedEvent(Guid.NewGuid(), _timeProvider.GetUtcNow(), totalPurged),
                ct).ConfigureAwait(false);
        }

        return totalPurged;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TimeSpan currentRetryDelay = MinRetryDelay;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(stoppingToken).ConfigureAwait(false);
                currentRetryDelay = MinRetryDelay;
                await Task.Delay(_pruneInterval, _timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                try
                {
                    await Task.Delay(currentRetryDelay, _timeProvider, stoppingToken).ConfigureAwait(false);
                    currentRetryDelay = TimeSpan.FromTicks(Math.Min(currentRetryDelay.Ticks * 2, MaxRetryDelay.Ticks));
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }
}
