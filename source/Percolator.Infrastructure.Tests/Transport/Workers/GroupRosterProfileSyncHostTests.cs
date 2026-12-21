using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Infrastructure.Events;
using Percolator.Infrastructure.Transport.Workers;
using Percolator.PluginSdk.Events;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Infrastructure.Tests.Transport.Workers;

[TestFixture]
public sealed class GroupRosterProfileSyncHostTests
{
    private sealed class ThrowingSyncService : IGroupRosterProfileSyncService
    {
        public int CallCount { get; private set; }

        public ValueTask SyncGroupMemberProfilesAsync(ChannelId channelId, PublicIdentityId localOwnerId, CancellationToken ct = default)
        {
            CallCount++;
            throw new InvalidOperationException("Simulated sync fault.");
        }
    }

    [Test]
    public async Task OnEventAsync_WhenServiceMissing_DoesNotCrashEventPublisher()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var bus = new InMemoryEventBus(NullLogger<InMemoryEventBus>.Instance);
        var host = new GroupRosterProfileSyncHost(
            services.GetRequiredService<IServiceScopeFactory>(),
            bus,
            NullLogger<GroupRosterProfileSyncHost>.Instance);

        await host.StartAsync(CancellationToken.None);

        var act = async () => await bus.PublishAsync(new GroupRosterSynchronizedApplicationEvent(
            ChannelId.New(), PublicIdentityId.New(), new EpochNumber(1), DateTimeOffset.UtcNow));

        await act.Should().NotThrowAsync();
        await host.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task OnEventAsync_WhenSyncThrows_IsolatesFaultAndContinuesDispatching()
    {
        var throwingSync = new ThrowingSyncService();
        var services = new ServiceCollection()
            .AddSingleton<IGroupRosterProfileSyncService>(throwingSync)
            .BuildServiceProvider();
        var bus = new InMemoryEventBus(NullLogger<InMemoryEventBus>.Instance);
        var host = new GroupRosterProfileSyncHost(
            services.GetRequiredService<IServiceScopeFactory>(),
            bus,
            NullLogger<GroupRosterProfileSyncHost>.Instance);

        await host.StartAsync(CancellationToken.None);

        await bus.PublishAsync(new GroupRosterSynchronizedApplicationEvent(
            ChannelId.New(), PublicIdentityId.New(), new EpochNumber(1), DateTimeOffset.UtcNow));
        await bus.PublishAsync(new GroupRosterSynchronizedApplicationEvent(
            ChannelId.New(), PublicIdentityId.New(), new EpochNumber(2), DateTimeOffset.UtcNow));

        throwingSync.CallCount.Should().Be(2);
        await host.StopAsync(CancellationToken.None);
    }
}
