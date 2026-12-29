namespace Percolator.ApplicationIntegrationTests.Hosting;

using System;
using System.IO;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Percolator.Application.Hosting;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Transport;

/// <summary>
/// S4 — <see cref="IRelayOpsSnapshot"/> counters under real gRPC traffic: live
/// drain subscribers, rate-limiter drops, swarm registrations, and transfer
/// pipes — observed through the same concrete-singleton wiring
/// <c>ServeComposition</c> uses, zero synthetic pokes.
/// </summary>
[TestFixture]
public sealed class RelayOpsSnapshotIntegrationTests
{
    private TestNetworkTopology _topology = null!;
    private string _tempRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _topology = new TestNetworkTopology();
        _tempRoot = Path.Combine(Path.GetTempPath(), $"relay-ops-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [TearDown]
    public async Task TearDown()
    {
        await _topology.DisposeAsync().ConfigureAwait(false);
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    [Test]
    public async Task SubscriberAndRateLimitCounters_MoveUnderLiveTraffic()
    {
        var relay = await _topology.CreateRelayAsync(
            rateLimiterOptions: new AuthenticatedMemberRateLimiterOptions { MaxRequestsPerMinute = 2 })
            .ConfigureAwait(false);
        var persona = await _topology.Persona("RateLimited").LinkedTo(relay).BuildAsync().ConfigureAwait(false);
        var snapshot = relay.Services.GetRequiredService<IRelayOpsSnapshot>();

        // The drain loop holds ConnectMailboxStream open → subscriber gauge rises.
        await WaitForCaptureAsync(snapshot, s => s.NotificationSubscriberCount > 0)
            .ConfigureAwait(false);

        // Stopping drain closes the stream → gauge returns to 0.
        await persona.StopDrainAsync().ConfigureAwait(false);
        await WaitForCaptureAsync(snapshot, s => s.NotificationSubscriberCount == 0)
            .ConfigureAwait(false);

        // Burst FetchPreKeyBundle past MaxRequestsPerMinute=2 — the endpoint
        // validates TargetIdentityId length before consulting the limiter, so a
        // valid 16-byte id reaches TryConsumeAsync and late calls drop with
        // ResourceExhausted.
        using var scope = persona.Services.CreateScope();
        var tokens = (await scope.ServiceProvider.GetRequiredService<IRelayDirectory>()
            .GetMailboxTokensAsync(persona.IdentityId, persona.DeviceId, relay.RelayIdentityId)
            .ConfigureAwait(false)).Value!;
        var channel = persona.Services.GetRequiredService<IPeerGrpcChannelFactory>()
            .GetOrCreateChannel(relay.Endpoint.ToUri(), ChannelPoolKind.Authenticated);
        var client = new AuthenticatedRelayService.AuthenticatedRelayServiceClient(channel);

        var exhausted = 0;
        for (var i = 0; i < 5; i++)
        {
            try
            {
                await client.FetchPreKeyBundleAsync(new FetchPreKeyBundleRequestProto
                {
                    OwnerIdentityId = ByteString.CopyFrom(persona.IdentityId.ToByteArray()),
                    DeviceId = persona.DeviceId.Value,
                    DrainToken = ByteString.CopyFrom(tokens.DrainToken.Span),
                    TargetIdentityId = ByteString.CopyFrom(persona.IdentityId.ToByteArray()),
                }).ResponseAsync.ConfigureAwait(false);
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.ResourceExhausted)
            {
                exhausted++;
            }
        }

        exhausted.Should().BeGreaterThanOrEqualTo(3,
            "calls past the 2-per-minute budget must drop with ResourceExhausted");
        snapshot.Capture().RateLimitedDropCount.Should().BeGreaterThan(0,
            "the endpoint limiter instance must be the same object Capture() reads");
    }

    [Test]
    public async Task SwarmAndPipeCounters_MoveDuringSeeding()
    {
        var pipePolicy = new RelayHostingPolicy(
            enabledFeatures: RelayFeatureFlags.DefaultCore | RelayFeatureFlags.SwarmTracker | RelayFeatureFlags.TransferPipe);
        var relay = await _topology.CreateRelayAsync(pipePolicy).ConfigureAwait(false);
        var snapshot = relay.Services.GetRequiredService<IRelayOpsSnapshot>();

        // Direct ICE blocked → transfers fall back to relayed mTLS pipes.
        var alice = await _topology.Persona("Alice")
            .WithBlockedDirectIce()
            .WithFileTransfersEnabled()
            .LinkedTo(relay)
            .BuildAsync().ConfigureAwait(false);
        var bob = await _topology.Persona("Bob")
            .WithBlockedDirectIce()
            .WithFileTransfersEnabled()
            .LinkedTo(relay)
            .BuildAsync().ConfigureAwait(false);
        var pair = await _topology.ConnectViaInviteUrlAsync(alice, bob, relay, syncProfiles: false)
            .ConfigureAwait(false);

        var transfer = await _topology.FileTransfer(
                sender: alice,
                pair.ChannelFor(alice),
                recipients: [bob],
                _tempRoot,
                bundleName: "OpsCountersBundle")
            .WithDeterministicFile("payload/ops.bin", 1_048_576, seed: 707)
            .InitiateAsync().ConfigureAwait(false);
        await transfer.WaitForPendingOffersAsync(TimeSpan.FromSeconds(15), bob).ConfigureAwait(false);

        // Deterministic capture point: after verified seeding begins, the swarm
        // registrations and OpenTransferPipe streams are held open.
        await transfer.AcceptAndAwaitVerifiedSeedingAsync(TimeSpan.FromSeconds(30), bob).ConfigureAwait(false);
        var duringSeeding = snapshot.Capture();
        duringSeeding.ActiveSwarmCount.Should().BeGreaterThan(0,
            "seeding keeps the swarm registered on the relay");
        duringSeeding.ActivePipeCount.Should().BeGreaterThan(0,
            "blocked direct ICE forces the mTLS transfer pipe");

        await transfer.StopSeedingAndAssertCleanTeardownAsync(relay, alice, bob).ConfigureAwait(false);
        var afterTeardown = snapshot.Capture();
        afterTeardown.ActiveSwarmCount.Should().Be(0);
        afterTeardown.ActivePipeCount.Should().Be(0);
    }

    private static async Task WaitForCaptureAsync(
        IRelayOpsSnapshot snapshot,
        Func<RelayOpsSnapshot, bool> predicate,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            if (predicate(snapshot.Capture()))
            {
                return;
            }
            await Task.Delay(150).ConfigureAwait(false);
        }
        predicate(snapshot.Capture()).Should().BeTrue(
            $"snapshot did not satisfy the predicate in time; last capture: {snapshot.Capture()}");
    }
}
