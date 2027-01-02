namespace Percolator.ApplicationIntegrationTests.Scenarios;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.ApplicationIntegrationTests.Harness.Builders;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.Model;

[TestFixture]
public sealed class PeerForgetAndRehandshakeIntegrationTests
{
    // Phase 3 is THE REPRO: pre-fix it fails at WaitForChannelStatusAsync because
    // nothing on B produces the share-back that activates A's pending side.
    [TestCase(RelayPersistenceProvider.Sqlite)]
    [TestCase(RelayPersistenceProvider.Postgres)]
    public async Task PeerLifecycle_Forget_Rehandshake_Quarantine_Blocked_And_RejectRestage(
        RelayPersistenceProvider provider)
    {
        var postgresOptions = await TestRelayServerBootstrap.ResolvePostgresOptionsAsync(provider).ConfigureAwait(false);
        await using var topology = new TestNetworkTopology();
        var relay = await topology.CreateRelayAsync(postgresOptions: postgresOptions).ConfigureAwait(false);
        var alice = await topology.Persona("Alice").LinkedTo(relay).BuildAsync().ConfigureAwait(false);
        var bob = await topology.Persona("Bob").LinkedTo(relay).BuildAsync().ConfigureAwait(false);
        var carol = await topology.Persona("Carol").LinkedTo(relay).BuildAsync().ConfigureAwait(false);

        // === Phase 1: baseline connect + chat ===
        var aliceBob = await topology.ConnectViaInviteUrlAsync(alice, bob, relay, syncProfiles: false).ConfigureAwait(false);
        await aliceBob.SendAndAwaitAsync(alice, "before-forget").ConfigureAwait(false);
        await aliceBob.SendAndAwaitAsync(bob, "ack").ConfigureAwait(false);

        // === Phase 2: Alice forgets Bob — A purged, B untouched ===
        await alice.ForgetPeerAsync(bob.IdentityId).ConfigureAwait(false);
        await alice.AssertPeerForgottenAsync(bob.IdentityId, relay.RelayIdentityId).ConfigureAwait(false);
        (await bob.GetDirectChannelStatusAsync(aliceBob.ChannelFor(bob)).ConfigureAwait(false))
            .Should().Be(DirectChannelStatus.Active, "B's channel is untouched by A's forget");
        (await bob.GetPeerContactAsync(alice.IdentityId).ConfigureAwait(false))!.State
            .Should().Be(ContactState.Active, "B's contact is untouched by A's forget");

        // Post-forget silence pin: B's message to A drops with zero receipt — a
        // forgotten peer can neither probe A's liveness nor auto-heal the pair.
        await bob.SendChatAsync(aliceBob.ChannelFor(bob), "post-forget-probe").ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        await alice.AssertPeerForgottenAsync(bob.IdentityId, relay.RelayIdentityId).ConfigureAwait(false);
        (await alice.GetPendingHandshakeCountAsync(bob.IdentityId).ConfigureAwait(false))
            .Should().Be(0, "a forgotten sender's traffic stages nothing");

        // === Phase 3: A re-handshakes — THE REPRO ===
        // Inline steps — NOT ConnectViaInviteUrlAsync: its unconditional
        // ShareProfileOrCapabilityAsync (DirectChatScenarioDriver.cs:91) masks the defect.
        var inviteUri = await bob.CreateInvitationAsync(relay.Endpoint).ConfigureAwait(false);
        var aliceChannelId = await alice.ConnectWithInvitationAsync(inviteUri).ConfigureAwait(false);
        aliceChannelId.Should().Be(aliceBob.ChannelFor(alice));
        await alice.WaitForChannelStatusAsync(aliceChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        await alice.WaitForContactStateAsync(bob.IdentityId, ContactState.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Share-back's observable payload effects:
        (await alice.WaitForPeerRoutingCapabilityAsync(bob.IdentityId, TimeSpan.FromSeconds(10)).ConfigureAwait(false))
            .Should().NotBeNull("B's share-back repopulates A's PeerMailboxRouting (UAK/delivery token)");
        var bobRecord = await bob.GetRatchetSessionRecordAsync(alice.IdentityId, relay.RelayIdentityId).ConfigureAwait(false);
        bobRecord!.ActiveSession.Should().NotBeNull();
        bobRecord.ArchivedSessions.Should().NotBeEmpty(
            "the pre-forget session is archived, not silently replaced; a delayed pre-forget "
            + "handshake re-drain may legitimately archive additional sessions");

        await aliceBob.SendAndAwaitAsync(alice, "a-after-rehandshake").ConfigureAwait(false);
        await aliceBob.SendAndAwaitAsync(bob, "b-after-rehandshake").ConfigureAwait(false);

        // === Phase 4: forgotten peer initiates inbound → quarantine ceremony ===
        await alice.ForgetPeerAsync(bob.IdentityId).ConfigureAwait(false);
        await bob.ForgetPeerAsync(alice.IdentityId).ConfigureAwait(false); // clean initiation
        var inviteUri2 = await alice.CreateInvitationAsync(relay.Endpoint).ConfigureAwait(false);
        var bobChannelId = await bob.ConnectWithInvitationAsync(inviteUri2).ConfigureAwait(false);
        await alice.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(10), bob.IdentityId).ConfigureAwait(false);
        await alice.ApproveContactAsync(bob.IdentityId).ConfigureAwait(false);
        var aliceBobChannelId = ChannelId.DeterministicForDirect(alice.IdentityId, bob.IdentityId, relay.RelayIdentityId);
        await alice.WaitForChannelStatusAsync(aliceBobChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        await bob.WaitForChannelStatusAsync(bobChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        await aliceBob.SendAndAwaitAsync(alice, "a-after-approval").ConfigureAwait(false);
        await aliceBob.SendAndAwaitAsync(bob, "b-after-approval").ConfigureAwait(false);

        // === Phase 5: blocked initiator → CONTACT_BLOCKED, zero share-back ===
        await alice.BlockPeerAsync(bob.IdentityId).ConfigureAwait(false); // contact → TrustLevel.Blocked
        await bob.ForgetPeerAsync(alice.IdentityId).ConfigureAwait(false);
        var inviteUri3 = await alice.CreateInvitationAsync(relay.Endpoint).ConfigureAwait(false);
        var bobBlockedChannelId = await bob.ConnectWithInvitationAsync(inviteUri3).ConfigureAwait(false);

        await Assert.ThrowsAsync<TimeoutException>(
            () => alice.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(3), bob.IdentityId)).ConfigureAwait(false);
        (await alice.GetPendingHandshakeCountAsync(bob.IdentityId).ConfigureAwait(false))
            .Should().Be(0, "a blocked sender stages no pending handshake");
        (await alice.GetPeerContactAsync(bob.IdentityId).ConfigureAwait(false))!.TrustLevel
            .Should().Be(PeerTrustLevel.Blocked);
        // Bob's recreated channel must stay pending UNLESS a delayed-but-authentic
        // pre-block handshake from Alice re-drains (at-least-once mailbox): a never-
        // before-delivered initiation is indistinguishable from a genuine simultaneous
        // initiation and legitimately wins DecidePeerInitiationPlacement — the consent
        // invariant is on ALICE's side, not Bob's channel state.
        var bobBlockedStatus = await bob.GetDirectChannelStatusAsync(bobBlockedChannelId).ConfigureAwait(false);
        (bobBlockedStatus is DirectChannelStatus.PendingAcceptance or DirectChannelStatus.Active)
            .Should().BeTrue(
                "a blocked initiator emits no share-back; only a stale pre-block handshake may activate");
        // The real pin: Alice processed nothing — no session, no share-back emission.
        (await alice.GetRatchetSessionRecordAsync(bob.IdentityId, relay.RelayIdentityId).ConfigureAwait(false))
            .Should().BeNull("a blocked sender's initiation is refused before any session commit");

        // === Phase 6: Rejected contact re-initiation → restaged consent ===
        var carolInvite = await alice.CreateInvitationAsync(relay.Endpoint).ConfigureAwait(false);
        await carol.ConnectWithInvitationAsync(carolInvite).ConfigureAwait(false);
        await alice.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(10), carol.IdentityId).ConfigureAwait(false);
        await alice.RejectContactRequestAsync(carol.IdentityId).ConfigureAwait(false);

        await carol.ForgetPeerAsync(alice.IdentityId).ConfigureAwait(false); // clean re-initiation
        var carolInvite2 = await alice.CreateInvitationAsync(relay.Endpoint).ConfigureAwait(false);
        var carolChannelId = await carol.ConnectWithInvitationAsync(carolInvite2).ConfigureAwait(false);
        await alice.WaitForInboundContactRequestAsync(TimeSpan.FromSeconds(10), carol.IdentityId).ConfigureAwait(false); // reopened
        await alice.ApproveContactAsync(carol.IdentityId).ConfigureAwait(false);
        var carolPairChannelId = ChannelId.DeterministicForDirect(alice.IdentityId, carol.IdentityId, relay.RelayIdentityId);
        await alice.WaitForChannelStatusAsync(carolPairChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        await carol.WaitForChannelStatusAsync(carolChannelId, DirectChannelStatus.Active, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        var aliceCarol = new DirectChatScenarioDriver(alice, carol, relay.Endpoint, relay.RelayIdentityId);
        await aliceCarol.SendAndAwaitAsync(alice, "a-to-carol-after-approve").ConfigureAwait(false);
        await aliceCarol.SendAndAwaitAsync(carol, "carol-to-a-after-approve").ConfigureAwait(false);
    }
}
