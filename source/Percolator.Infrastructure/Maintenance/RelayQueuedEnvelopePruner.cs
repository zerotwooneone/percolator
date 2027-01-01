using Percolator.Application.Delivery.Events;
using Percolator.Application.Ports;
using Percolator.PluginSdk.Events;

namespace Percolator.Infrastructure.Maintenance;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Percolator.Domain.Delivery.Ports;

public sealed class RelayQueuedEnvelopePruner : BackgroundService
{
    private readonly IRelayMailboxCapabilityStore _store;
    private readonly IEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RelayQueuedEnvelopePruner> _logger;
    private readonly ISelfHostedRelayIdentityContext? _selfHostedRelay;
    private readonly TimeSpan _pruneInterval;
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    public RelayQueuedEnvelopePruner(
        IRelayMailboxCapabilityStore store,
        IEventPublisher eventPublisher,
        TimeProvider timeProvider,
        ILogger<RelayQueuedEnvelopePruner> logger,
        TimeSpan? pruneInterval = null,
        ISelfHostedRelayIdentityContext? selfHostedRelay = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _selfHostedRelay = selfHostedRelay;
        _pruneInterval = pruneInterval ?? TimeSpan.FromHours(1);
    }

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        if (_selfHostedRelay is not null && _selfHostedRelay.RelayIdentityId is null)
        {
            return 0;
        }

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
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Queued-envelope sweep failed; retrying in {RetryDelay}",
                    currentRetryDelay);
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
