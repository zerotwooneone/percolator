namespace Percolator.Infrastructure.Tests.Transport.Workers;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.Events;
using Percolator.Infrastructure.Transport.Workers;

[TestFixture]
public sealed class OutboxDispatchHostTests
{
    private sealed class CountingOutboxRepository : IOutboxRepository
    {
        private readonly SemaphoreSlim _batchSignal = new(0);

        public int ProcessBatchCalls { get; private set; }

        public async Task WaitForBatchAsync(TimeSpan timeout)
        {
            var acquired = await _batchSignal.WaitAsync(timeout);
            acquired.Should().BeTrue("Expected OutboxWorker to process a batch within timeout");
        }

        public Task<IReadOnlyList<OutboxJob>> ClaimDuePendingJobsAsync(int batchSize, string workerInstanceId, TimeSpan leaseDuration, CancellationToken ct = default)
        {
            ProcessBatchCalls++;
            _batchSignal.Release();
            return Task.FromResult<IReadOnlyList<OutboxJob>>(Array.Empty<OutboxJob>());
        }

        public Task<IReadOnlyList<OutboxJob>> GetDuePendingJobsAsync(DateTimeOffset nowUtc, int limit, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<OutboxJob>>(Array.Empty<OutboxJob>());
        }

        public Task<OutboxJob?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<OutboxJob?>(null);
        public Task<IReadOnlyList<OutboxJob>> GetPendingJobsForOwnerAsync(PublicIdentityId ownerId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<OutboxJob>>(Array.Empty<OutboxJob>());
        public Task SaveAsync(OutboxJob job, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoOpTransportDispatcher : ITransportDispatcher
    {
        public ValueTask<DomainResult> SendAsync(OutboxJob job, CancellationToken ct = default)
            => ValueTask.FromResult(DomainResult.Success());

        public ValueTask<DomainResult<Percolator.Domain.Delivery.ValueObjects.MismatchedDeviceSet?>> SendMultiDeviceAsync(
            IReadOnlyList<OutboxJob> deviceJobs,
            CancellationToken ct = default)
            => ValueTask.FromResult(DomainResult<Percolator.Domain.Delivery.ValueObjects.MismatchedDeviceSet?>.Success(null));

        public ValueTask<DomainResult<Percolator.Domain.Delivery.ValueObjects.MultiRecipientEnqueueOutcome>> SendGroupAsync(
            OutboxJob job,
            CancellationToken ct = default)
            => ValueTask.FromResult(DomainResult<Percolator.Domain.Delivery.ValueObjects.MultiRecipientEnqueueOutcome>.Success(
                new Percolator.Domain.Delivery.ValueObjects.MultiRecipientEnqueueOutcome([], [])));
    }

    private sealed class NoOpPairwiseDeviceEncryptor : Percolator.Application.Egress.IPairwiseDeviceEncryptor
    {
        public ValueTask<DomainResult> EncryptForTargetDevicesAsync(
            OutboxJob job,
            IReadOnlyDictionary<Percolator.Domain.Identities.ValueObjects.DeviceId, Percolator.Domain.Identities.ValueObjects.PreKeyBundle>? healedBundles = null,
            CancellationToken ct = default)
            => ValueTask.FromResult(DomainResult.Success());
    }

    private sealed class NoOpPeerDeviceRegistrationStore : Percolator.Application.Ports.IPeerDeviceRegistrationStore
    {
        public Task UpsertAsync(PublicIdentityId peerId, Percolator.Domain.Delivery.ValueObjects.RelayEndpoint relayEndpoint, Percolator.Domain.Identities.ValueObjects.DeviceId deviceId, Percolator.Domain.Identities.ValueObjects.RegistrationId registrationId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyDictionary<Percolator.Domain.Identities.ValueObjects.DeviceId, Percolator.Domain.Identities.ValueObjects.RegistrationId>> GetDeviceMapAsync(PublicIdentityId peerId, Percolator.Domain.Delivery.ValueObjects.RelayEndpoint relayEndpoint, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Percolator.Domain.Identities.ValueObjects.DeviceId, Percolator.Domain.Identities.ValueObjects.RegistrationId>>(new Dictionary<Percolator.Domain.Identities.ValueObjects.DeviceId, Percolator.Domain.Identities.ValueObjects.RegistrationId>());
        public Task RemoveAsync(PublicIdentityId peerId, Percolator.Domain.Delivery.ValueObjects.RelayEndpoint relayEndpoint, Percolator.Domain.Identities.ValueObjects.DeviceId deviceId, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpsertIdentityKeyAsync(PublicIdentityId peerId, Percolator.Domain.Identities.ValueObjects.IdentityKey identityKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task<Percolator.Domain.Identities.ValueObjects.IdentityKey?> GetIdentityKeyAsync(PublicIdentityId peerId, CancellationToken ct = default) => Task.FromResult<Percolator.Domain.Identities.ValueObjects.IdentityKey?>(null);
    }

    private sealed class NoOpGroupKeyDistributionService : Percolator.Application.Ports.IGroupKeyDistributionService
    {
        public ValueTask<DomainResult> EnsureSenderKeyDistributedAsync(Percolator.Domain.Channels.Model.GroupChannel group, PublicIdentityId ownerId, CancellationToken ct = default) => ValueTask.FromResult(DomainResult.Success());
        public ValueTask<DomainResult> InvalidateSenderKeyAsync(Percolator.Domain.Channels.ValueObjects.ChannelId channelId, PublicIdentityId ownerId, CancellationToken ct = default) => ValueTask.FromResult(DomainResult.Success());
        public ValueTask<DomainResult> ProcessInboundDistributionAsync(Percolator.PluginSdk.InboundPayloadContext context, CancellationToken ct = default) => ValueTask.FromResult(DomainResult.Success());
        public ValueTask<DomainResult> RedistributeSenderKeyAsync(Percolator.Domain.Channels.ValueObjects.ChannelId channelId, PublicIdentityId ownerId, PublicIdentityId targetMemberId, Percolator.Domain.Identities.ValueObjects.DeviceId targetDeviceId, CancellationToken ct = default) => ValueTask.FromResult(DomainResult.Success());
    }

    private class NoOpInterfaceProxy : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) => null;
        public static T Create<T>() where T : class => Create<T, NoOpInterfaceProxy>();
    }

    [Test]
    public async Task OutboxDispatchHost_WakesOnEnqueuedEvent_ProcessesBatch()
    {
        var services = new ServiceCollection();
        var repo = new CountingOutboxRepository();
        services.AddSingleton<IOutboxRepository>(repo);
        services.AddSingleton<ITransportDispatcher, NoOpTransportDispatcher>();
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        var peerDevices = new NoOpPeerDeviceRegistrationStore();
        var timeProvider = new SystemDateTimeProvider();
        var healer = new MismatchedDeviceHealer(
            peerDevices,
            NoOpInterfaceProxy.Create<Percolator.Application.Ports.IRatchetSessionRepository>(),
            NoOpInterfaceProxy.Create<Percolator.Domain.Identities.Ports.IPeerContactRepository>(),
            NoOpInterfaceProxy.Create<Percolator.PluginSdk.Profiles.IPeerMailboxRoutingRepository>(),
            NoOpInterfaceProxy.Create<Percolator.Application.Delivery.Ports.IRelayAnonymousPreKeyClient>(),
            new Percolator.Application.Services.GroupSendEndorsementCoordinator(
                NoOpInterfaceProxy.Create<Percolator.Application.Ports.IGroupSendEndorsementStore>(),
                NoOpInterfaceProxy.Create<Percolator.Domain.Security.Ports.IZkProofEngine>(),
                NoOpInterfaceProxy.Create<Percolator.Domain.Security.Ports.IGroupCredentialsRepository>(),
                NoOpInterfaceProxy.Create<Percolator.Domain.Channels.Ports.IChannelRepository>(),
                timeProvider),
            NoOpInterfaceProxy.Create<Percolator.Application.Ports.IHandshakeInitiator>(),
            NoOpInterfaceProxy.Create<Percolator.Domain.Security.Ports.ICryptoEngine>(),
            NoOpInterfaceProxy.Create<Percolator.Application.Ports.ILocalDeviceContext>(),
            timeProvider,
            NoOpInterfaceProxy.Create<Percolator.Application.Ports.IPeerIdentityKeyPinStore>(),
            NoOpInterfaceProxy.Create<Percolator.Application.Ports.IChannelLockService>(),
            NullLogger<MismatchedDeviceHealer>.Instance);
        services.AddScoped(sp => new OutboxWorker(
            repo,
            sp.GetRequiredService<ITransportDispatcher>(),
            sp.GetRequiredService<IDateTimeProvider>(),
            healer,
            new NoOpPairwiseDeviceEncryptor(),
            peerDevices,
            new NoOpGroupKeyDistributionService()));

        var sp = services.BuildServiceProvider();
        var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
        var eventBus = new InMemoryEventBus(NullLogger<InMemoryEventBus>.Instance);
        var options = new OutboxDispatchHostOptions
        {
            BatchSize = 10,
            PollInterval = Timeout.InfiniteTimeSpan
        };

        using var host = new OutboxDispatchHost(
            scopeFactory,
            eventBus,
            options,
            NullLogger<OutboxDispatchHost>.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await host.StartAsync(cts.Token);

        // Initial startup check
        await repo.WaitForBatchAsync(TimeSpan.FromSeconds(2));
        repo.ProcessBatchCalls.Should().Be(1);

        // Publish event - this must trigger event-driven wakeup without any polling timer
        await eventBus.PublishAsync(new OutboxJobEnqueuedEvent(Guid.NewGuid(), PublicIdentityId.New(), DateTimeOffset.UtcNow), cts.Token);

        // Deterministically await batch processing
        await repo.WaitForBatchAsync(TimeSpan.FromSeconds(2));
        repo.ProcessBatchCalls.Should().Be(2);

        await host.StopAsync(CancellationToken.None);
    }
}
