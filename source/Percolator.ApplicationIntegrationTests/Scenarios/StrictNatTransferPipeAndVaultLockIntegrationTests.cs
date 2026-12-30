namespace Percolator.ApplicationIntegrationTests.Scenarios;

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Delivery.Hosting;

[TestFixture]
public sealed class StrictNatTransferPipeAndVaultLockIntegrationTests
{
    private TestNetworkTopology _topology = null!;
    private string _tempRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _topology = new TestNetworkTopology();
        _tempRoot = Path.Combine(Path.GetTempPath(), "PercolatorJ3", Guid.NewGuid().ToString("N"));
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
    public async Task StrictNat_Tls13MtlsTransferPipeZeroDiskFallback_And_SubSecondVaultLockTeardownAndResume()
    {
        // Issuance budgets are live singletons now — this scenario consumes more than
        // the default 2-per-5-min transfer credentials across transfer1, accept, vault
        // lock, unlock, and transfer2. Widen them: the scenario exercises the pipe
        // feature set, not abuse bounds.
        var pipePolicy = new RelayHostingPolicy(
            enabledFeatures: RelayFeatureFlags.DefaultCore | RelayFeatureFlags.SwarmTracker | RelayFeatureFlags.TransferPipe,
            transferCredentialIssuanceBurst: 100_000);
        var relay = await _topology.CreateRelayAsync(pipePolicy).ConfigureAwait(false);

        string aliceDb = Path.Combine(_tempRoot, "alice_vault.db");
        string bobDb = Path.Combine(_tempRoot, "bob_vault.db");

        var alice = await _topology.Persona("Alice")
            .WithFileBackedVault(aliceDb)
            .WithBlockedDirectIce()
            .WithFileTransfersEnabled()
            .LinkedTo(relay)
            .BuildAsync().ConfigureAwait(false);

        var bob = await _topology.Persona("Bob")
            .WithFileBackedVault(bobDb)
            .WithBlockedDirectIce()
            .WithFileTransfersEnabled()
            .LinkedTo(relay)
            .BuildAsync().ConfigureAwait(false);

        var pair = await _topology.ConnectViaInviteUrlAsync(alice, bob, relay, syncProfiles: false).ConfigureAwait(false);

        // 1. Direct ICE is blocked -> falls back automatically to TLS 1.3 mTLS TransferPipe with zero relay disk writes
        var transfer1 = await _topology.FileTransfer(
                sender: alice,
                pair.ChannelFor(alice),
                recipients: [bob],
                _tempRoot,
                bundleName: "StrictNatBundle")
            .WithDeterministicFile("payload/strict_nat.bin", 1_048_576, seed: 707)
            .InitiateAsync().ConfigureAwait(false);

        await transfer1.WaitForPendingOffersAsync(TimeSpan.FromSeconds(15), bob).ConfigureAwait(false);
        await transfer1.AcceptAndAwaitVerifiedSeedingAsync(TimeSpan.FromSeconds(30), bob).ConfigureAwait(false);

        if (Directory.Exists(relay.BlobStorageDirectory))
        {
            Directory.GetFiles(relay.BlobStorageDirectory, "*", SearchOption.AllDirectories)
                .Should().BeEmpty("TransferPipe must stream zero-disk without writing bytes to relay storage");
        }

        // 2. Vault Lock on Bob must close active sockets and unregister from SwarmTracker in < 1s
        var bobId = bob.IdentityId;
        var bobTransport = bob.Services.GetRequiredService<ITransferPeerTransport>();

        var sw = Stopwatch.StartNew();
        await bob.DisposeAsync().ConfigureAwait(false);
        sw.Stop();

        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1), "Vault Lock teardown must complete in < 1s");
        bobTransport.ActiveConnectionCount.Should().Be(0);

        await transfer1.StopSeedingAndAssertCleanTeardownAsync(relay, alice).ConfigureAwait(false);

        // 3. Unlock Bob from persisted SQLite vault file and complete a post-unlock transfer cleanly
        var bobUnlocked = await TestPersonaNode.UnlockFromVaultFileAsync(bobId, "Bob", bobDb).ConfigureAwait(false);
        _topology.TrackPersona(bobUnlocked);
        bobUnlocked.EnableFileTransfers();

        var transfer2 = await _topology.FileTransfer(
                sender: alice,
                pair.ChannelFor(alice),
                recipients: [bobUnlocked],
                _tempRoot,
                bundleName: "PostUnlockBundle")
            .WithDeterministicFile("payload/resumed.bin", 524_288, seed: 808)
            .InitiateAsync().ConfigureAwait(false);

        await transfer2.WaitForPendingOffersAsync(TimeSpan.FromSeconds(15), bobUnlocked).ConfigureAwait(false);
        await transfer2.AcceptAndAwaitVerifiedSeedingAsync(TimeSpan.FromSeconds(30), bobUnlocked).ConfigureAwait(false);

        await transfer2.StopSeedingAndAssertCleanTeardownAsync(relay, alice, bobUnlocked).ConfigureAwait(false);
    }
}
