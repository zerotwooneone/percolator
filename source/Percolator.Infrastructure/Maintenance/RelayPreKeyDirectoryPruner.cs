using Percolator.Application.Delivery.Events;
using Percolator.Application.Ports;
using Percolator.PluginSdk.Events;

namespace Percolator.Infrastructure.Maintenance;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Percolator.Domain.Delivery.Ports;

public sealed class RelayPreKeyDirectoryPruner : BackgroundService
{
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly IRelayPreKeyRepository? _repository;
    private readonly IEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;
    private readonly ISelfHostedRelayIdentityContext? _selfHostedRelay;
    private readonly TimeSpan _pruneInterval;
    private readonly TimeSpan _retentionWindow;
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    public RelayPreKeyDirectoryPruner(
        IServiceScopeFactory scopeFactory,
        IEventPublisher eventPublisher,
        TimeProvider timeProvider,
        TimeSpan? pruneInterval = null,
        TimeSpan? retentionWindow = null,
        ISelfHostedRelayIdentityContext? selfHostedRelay = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _selfHostedRelay = selfHostedRelay;
        _pruneInterval = pruneInterval ?? TimeSpan.FromHours(24);
        _retentionWindow = retentionWindow ?? TimeSpan.FromDays(30);
    }

    internal RelayPreKeyDirectoryPruner(
        IRelayPreKeyRepository repository,
        IEventPublisher eventPublisher,
        TimeProvider timeProvider,
        TimeSpan? pruneInterval = null,
        TimeSpan? retentionWindow = null,
        ISelfHostedRelayIdentityContext? selfHostedRelay = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _selfHostedRelay = selfHostedRelay;
        _pruneInterval = pruneInterval ?? TimeSpan.FromHours(24);
        _retentionWindow = retentionWindow ?? TimeSpan.FromDays(30);
    }

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        if (_selfHostedRelay is not null && _selfHostedRelay.RelayIdentityId is null)
        {
            return 0;
        }

        DateTimeOffset cutoffTime = _timeProvider.GetUtcNow() - _retentionWindow;
        int totalPurged;

        if (_repository is not null)
        {
            totalPurged = await _repository.PruneExpiredAsync(cutoffTime, ct).ConfigureAwait(false);
        }
        else
        {
            await using var scope = _scopeFactory!.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IRelayPreKeyRepository>();
            totalPurged = await repository.PruneExpiredAsync(cutoffTime, ct).ConfigureAwait(false);
        }

        if (totalPurged > 0)
        {
            await _eventPublisher.PublishAsync(
                new RelayPreKeysPrunedEvent(Guid.NewGuid(), _timeProvider.GetUtcNow(), totalPurged),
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
