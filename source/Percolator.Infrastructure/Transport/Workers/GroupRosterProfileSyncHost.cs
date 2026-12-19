using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.PluginSdk.Events;

namespace Percolator.Infrastructure.Transport.Workers;

public sealed class GroupRosterProfileSyncHost : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IEventSubscriber _eventSubscriber;
    private IDisposable? _subscription;

    public GroupRosterProfileSyncHost(
        IServiceScopeFactory scopeFactory,
        IEventSubscriber eventSubscriber)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _eventSubscriber = eventSubscriber ?? throw new ArgumentNullException(nameof(eventSubscriber));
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
        using var scope = _scopeFactory.CreateScope();
        var sync = scope.ServiceProvider.GetService<IGroupRosterProfileSyncService>();
        if (sync is not null)
        {
            await sync.SyncGroupMemberProfilesAsync(ev.ChannelId, ev.LocalOwnerId, ct).ConfigureAwait(false);
        }
    }
}
