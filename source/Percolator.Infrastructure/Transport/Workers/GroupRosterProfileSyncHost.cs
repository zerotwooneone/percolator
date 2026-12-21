using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.PluginSdk.Events;

namespace Percolator.Infrastructure.Transport.Workers;

public sealed class GroupRosterProfileSyncHost : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IEventSubscriber _eventSubscriber;
    private readonly ILogger<GroupRosterProfileSyncHost> _logger;
    private IDisposable? _subscription;

    public GroupRosterProfileSyncHost(
        IServiceScopeFactory scopeFactory,
        IEventSubscriber eventSubscriber,
        ILogger<GroupRosterProfileSyncHost> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _eventSubscriber = eventSubscriber ?? throw new ArgumentNullException(nameof(eventSubscriber));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = _eventSubscriber.Subscribe<GroupRosterSynchronizedApplicationEvent>(OnEventAsync);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }

    private async ValueTask OnEventAsync(GroupRosterSynchronizedApplicationEvent ev, CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var sync = scope.ServiceProvider.GetRequiredService<IGroupRosterProfileSyncService>();
            await sync.SyncGroupMemberProfilesAsync(ev.ChannelId, ev.LocalOwnerId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled fault while syncing group roster profiles for channel {ChannelId}.", ev.ChannelId);
        }
    }
}
