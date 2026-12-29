using Percolator.Application.Delivery.Events;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;

namespace Percolator.Infrastructure.Maintenance;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

public sealed class RelayPendingRegistrationPruner : BackgroundService
{
    private readonly IPendingMailboxRegistrationRepository _repository;
    private readonly IEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RelayPendingRegistrationPruner> _logger;
    private readonly PublicIdentityId _relayIdentityId;
    private readonly TimeSpan _pendingTtl;
    private readonly TimeSpan _pruneInterval;
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    public RelayPendingRegistrationPruner(
        IPendingMailboxRegistrationRepository repository,
        IEventPublisher eventPublisher,
        TimeProvider timeProvider,
        ILogger<RelayPendingRegistrationPruner> logger,
        PublicIdentityId relayIdentityId,
        TimeSpan pendingTtl,
        TimeSpan? pruneInterval = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _relayIdentityId = relayIdentityId;
        if (pendingTtl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pendingTtl));
        }
        _pendingTtl = pendingTtl;
        _pruneInterval = pruneInterval ?? TimeSpan.FromHours(1);
    }

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        int totalPurged = await _repository.PruneStalePendingRegistrationsAsync(
            _relayIdentityId,
            _timeProvider.GetUtcNow() - _pendingTtl,
            ct).ConfigureAwait(false);

        if (totalPurged > 0)
        {
            await _eventPublisher.PublishAsync(
                new RelayPendingRegistrationsPrunedEvent(Guid.NewGuid(), _timeProvider.GetUtcNow(), totalPurged),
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
                    "Pending-registration sweep failed; retrying in {RetryDelay}",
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
