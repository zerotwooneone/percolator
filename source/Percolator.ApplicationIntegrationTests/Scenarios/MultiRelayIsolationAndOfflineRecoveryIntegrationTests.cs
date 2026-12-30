namespace Percolator.ApplicationIntegrationTests.Scenarios;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.ApplicationIntegrationTests.Harness;

[TestFixture]
public sealed class MultiRelayIsolationAndOfflineRecoveryIntegrationTests
{
    /// <summary>
    /// Two deployment legs: relayA is always the embedded Desktop exchange
    /// (Sqlite); relayB runs Sqlite (Docker-free baseline — Option 3A isolation,
    /// offline buffering, and outage retry coverage never skips) or Postgres
    /// (heterogeneous topology — standalone community relay incl.
    /// StopAsync/RestartAsync recovery). One Postgres database models exactly
    /// one relay (unpartitioned capability/envelope schema), so the Postgres
    /// leg gives relayB the shared fixture DB while relayA stays on Sqlite.
    /// </summary>
    [TestCase(RelayPersistenceProvider.Sqlite)]
    [TestCase(RelayPersistenceProvider.Postgres)]
    public async Task MultiRelay_Option3AChannelAndRatchetIsolation_OfflineBuffering_And_OutboxOutageRetry(
        RelayPersistenceProvider relayBProvider)
    {
        var postgresOptions = await TestRelayServerBootstrap
            .ResolvePostgresOptionsAsync(relayBProvider)
            .ConfigureAwait(false);
        await using var topology = new TestNetworkTopology();
        var relayA = await topology.CreateRelayAsync().ConfigureAwait(false);
        var relayB = await topology.CreateRelayAsync(postgresOptions: postgresOptions).ConfigureAwait(false);

        var alice = await topology.Persona("Alice").LinkedTo(relayA, relayB).BuildAsync().ConfigureAwait(false);
        var bob = await topology.Persona("Bob").LinkedTo(relayA, relayB).BuildAsync().ConfigureAwait(false);

        // 1. Option 3A isolation: distinct DirectChannels and independent Double Ratchet sessions per relay
        var pairA = await topology.ConnectViaInviteUrlAsync(alice, bob, relayA, syncProfiles: false).ConfigureAwait(false);
        var pairB = await topology.ConnectViaInviteUrlAsync(alice, bob, relayB, syncProfiles: false).ConfigureAwait(false);

        pairA.ChannelFor(alice).Should().NotBe(pairB.ChannelFor(alice),
            "Option 3A must derive distinct ChannelIds per relay endpoint");

        await pairA.SendAndAwaitAsync(alice, "Hello via RelayA").ConfigureAwait(false);
        await pairA.SendAndAwaitAsync(bob, "Reply via RelayA").ConfigureAwait(false);
        await pairB.SendAndAwaitAsync(alice, "Hello via RelayB").ConfigureAwait(false);
        await pairB.SendAndAwaitAsync(bob, "Reply via RelayB").ConfigureAwait(false);

        // 2. Offline buffering on RelayA + transient relay outage & outbox retry on RelayB
        await bob.StopDrainAsync().ConfigureAwait(false);
        await alice.SendChatAsync(pairA.ChannelFor(alice), "Buffered offline 1", bob.IdentityId).ConfigureAwait(false);
        await alice.SendChatAsync(pairA.ChannelFor(alice), "Buffered offline 2", bob.IdentityId).ConfigureAwait(false);

        await relayB.StopAsync().ConfigureAwait(false);
        await alice.SendChatAsync(pairB.ChannelFor(alice), "Queued during RelayB outage", bob.IdentityId).ConfigureAwait(false);
        await alice.WaitForOutboxRetryAsync(TimeSpan.FromSeconds(10), minRetryCount: 1).ConfigureAwait(false);

        // Restart RelayB and resume Bob's drain loop -> all buffered & retried messages deliver cleanly
        await relayB.RestartAsync().ConfigureAwait(false);
        await bob.ResumeDrainAsync().ConfigureAwait(false);

        await bob.WaitForMessageAsync(pairA.ChannelFor(bob), "Buffered offline 1", TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await bob.WaitForMessageAsync(pairA.ChannelFor(bob), "Buffered offline 2", TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        await bob.WaitForMessageAsync(pairB.ChannelFor(bob), "Queued during RelayB outage", TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Post-recovery replies confirm zero ratchet corruption on either relay
        await pairA.SendAndAwaitAsync(bob, "RelayA healthy after offline drain").ConfigureAwait(false);
        await pairB.SendAndAwaitAsync(bob, "RelayB healthy after outage recovery").ConfigureAwait(false);
    }
}
