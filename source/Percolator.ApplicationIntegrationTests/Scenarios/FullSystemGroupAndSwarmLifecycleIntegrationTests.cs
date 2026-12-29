namespace Percolator.ApplicationIntegrationTests.Scenarios;

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.ApplicationIntegrationTests.Harness.Builders;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk.Profiles;

[TestFixture]
public sealed class FullSystemGroupAndSwarmLifecycleIntegrationTests
{
    private TestNetworkTopology _topology = null!;
    private string _tempRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _topology = new TestNetworkTopology();
        _tempRoot = Path.Combine(Path.GetTempPath(), "PercolatorJ1", Guid.NewGuid().ToString("N"));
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

    [TestCase(RelayPersistenceProvider.Sqlite)]
    [TestCase(RelayPersistenceProvider.Postgres)]
    public async Task FullSystem_FivePeer_Profiles_RichChat_Introductions_GroupAdmin_PostGenesisInvite_CreatorEviction_And_LateSwarmFileTransfer(
        RelayPersistenceProvider provider)
    {
        // =====================================================================
        // Phase 1: Relay creation, Peer1 onboarding, PreKeyBundle & Avatar Profile
        // =====================================================================
        var postgresOptions = await TestRelayServerBootstrap.ResolvePostgresOptionsAsync(provider).ConfigureAwait(false);
        var relayPolicy = new RelayHostingPolicy(
            enabledFeatures: RelayFeatureFlags.DefaultCore | RelayFeatureFlags.SwarmTracker);
        var relay1 = await _topology.CreateRelayAsync(relayPolicy, postgresOptions: postgresOptions).ConfigureAwait(false);
        relay1.StunEndpoint.Should().NotBeNull("UDP STUN responder must be active when SwarmTracker is enabled");

        var peer1 = await _topology.Persona("Peer1")
            .WithFileTransfersEnabled()
            .LinkedTo(relay1)
            .WithPublishedProfile("Founder", avatarSeed: 11)
            .BuildAsync().ConfigureAwait(false);

        (await relay1.GetAvailableOneTimePreKeyCountAsync(peer1.IdentityId).ConfigureAwait(false))
            .Should().BeGreaterThan(0, "Peer1 must have published a consumable PQXDH PreKeyBundle");
        peer1.PublishedProfileRevision.Should().BeGreaterThanOrEqualTo(1u);

        // =====================================================================
        // Phase 2: Peer2 invite-URL handshake & bidirectional relay profile/avatar sync
        // =====================================================================
        var peer2 = await _topology.Persona("Peer2")
            .WithFileTransfersEnabled()
            .LinkedTo(relay1)
            .WithPublishedProfile("Builder", avatarSeed: 22)
            .BuildAsync().ConfigureAwait(false);

        var pair12 = await _topology.ConnectViaInviteUrlAsync(peer1, peer2, relay1, syncProfiles: true).ConfigureAwait(false);

        // =====================================================================
        // Phase 3: 1:1 bidirectional messaging (3+ each), zero-plaintext relay check,
        //          rich mutations (edit/reaction/delete), and non-retroactive disappearing timer
        // =====================================================================
        // Pause Peer2 briefly to inspect sealed envelope on Relay1 before drain
        await peer2.StopDrainAsync().ConfigureAwait(false);
        var m1 = await peer1.SendChatAsync(pair12.ChannelFor(peer1), "Peer1 message 1", peer2.IdentityId).ConfigureAwait(false);
        await WaitForQueueDepthAsync(relay1, peer2.IdentityId, minDepth: 1, TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        var relayCapStore = relay1.Services.GetRequiredService<IRelayMailboxCapabilityStore>();
        var queued = await relayCapStore.GetEnvelopesAsync(new RelayDeviceAccountId(peer2.IdentityId, DeviceId.Primary)).ConfigureAwait(false);
        queued.Should().NotBeEmpty();
        var rawPayload = queued[0].EnvelopePayload.ToArray();
        Encoding.UTF8.GetString(rawPayload).Should().NotContain("Peer1 message 1", "relay must never observe cleartext message body");
        rawPayload.AsSpan().IndexOf(peer1.IdentityId.ToByteArray()).Should().Be(-1, "relay must never observe plaintext sender IdentityId");

        await peer2.ResumeDrainAsync().ConfigureAwait(false);
        await peer2.WaitForMessageAsync(pair12.ChannelFor(peer2), "Peer1 message 1", TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        var m2 = await pair12.SendAndAwaitAsync(peer1, "Peer1 message 2").ConfigureAwait(false);
        var m3 = await pair12.SendAndAwaitAsync(peer1, "Peer1 message 3").ConfigureAwait(false);
        var r1 = await pair12.SendAndAwaitAsync(peer2, "Peer2 reply 1").ConfigureAwait(false);
        var r2 = await pair12.SendAndAwaitAsync(peer2, "Peer2 reply 2").ConfigureAwait(false);
        var r3 = await pair12.SendAndAwaitAsync(peer2, "Peer2 reply 3").ConfigureAwait(false);

        await pair12.EditAndAwaitAsync(peer1, m1, "Peer1 message 1 (edited)").ConfigureAwait(false);
        await pair12.ReactAndAwaitAsync(peer2, m2, "👍").ConfigureAwait(false);
        await pair12.DeleteAndAwaitTombstoneAsync(peer1, m3).ConfigureAwait(false);

        await pair12.SetDisappearingTimerAndAwaitSyncAsync(peer1, timerSeconds: 1u).ConfigureAwait(false);
        var ephemeral12 = await pair12.SendAndAwaitAsync(peer2, "Ephemeral 1:1 message").ConfigureAwait(false);

        await Task.Delay(1200).ConfigureAwait(false);
        ulong nowMs1 = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await pair12.PurgeExpiredAndAssertAsync(
            nowMs1,
            expectedPurgedIds: [ephemeral12],
            expectedSurvivingIds: [m1, m2, r1, r2, r3]).ConfigureAwait(false);
        await pair12.SetDisappearingTimerAndAwaitSyncAsync(peer1, timerSeconds: null).ConfigureAwait(false);

        // =====================================================================
        // Phase 4: Peer3 onboarding, Peer1 <-> Peer3 handshake & declined introduction guard
        // =====================================================================
        var peer3 = await _topology.Persona("Peer3")
            .WithFileTransfersEnabled()
            .LinkedTo(relay1)
            .WithPublishedProfile("Reviewer", avatarSeed: 33)
            .BuildAsync().ConfigureAwait(false);

        await _topology.ConnectViaInviteUrlAsync(inviter: peer3, invitee: peer1, relay1, syncProfiles: true).ConfigureAwait(false);

        var declinedPair = await DirectChatScenarioDriver.IntroduceAsync(
            relay1,
            introducer: peer1,
            targetToIntroduce: peer3,
            cardRecipient: peer2,
            targetApproves: false).ConfigureAwait(false);
        declinedPair.Should().BeNull("Peer3 declined consent so Peer2 and Peer3 must remain strict non-contacts");

        // =====================================================================
        // Phase 5: Group V2 (Peer1, Peer2, Peer3), group chat, non-contact Peer3 <-> Peer2
        //          profile/avatar sync & group disappearing timer
        // =====================================================================
        var group = await _topology.CreateGroupScenarioAsync(
            creator: peer1,
            relay1,
            "Percolator Core",
            initialInvitees: [peer2, peer3]).ConfigureAwait(false);

        var g1 = await group.BroadcastAndVerifyAsync(peer1, "Welcome to Percolator Core!").ConfigureAwait(false);
        var g2 = await group.BroadcastAndVerifyAsync(peer2, "Peer2 checking in!").ConfigureAwait(false);
        var g3 = await group.BroadcastAndVerifyAsync(peer3, "Peer3 checking in!").ConfigureAwait(false);

        // Non-contact Peer2 <-> Peer3 must automatically sync profiles & avatars via GroupRosterProfileSyncHost
        await group.WaitForCoMemberProfilesAndAvatarsAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        using (var p3Scope = peer3.Services.CreateScope())
        {
            var p3Channels = p3Scope.ServiceProvider.GetRequiredService<IChannelRepository>();
            (await p3Channels.GetDirectByPeerAsync(peer3.IdentityId, peer2.IdentityId).ConfigureAwait(false))
                .Should().BeNull("Peer3 fetched Peer2's profile/avatar without any 1:1 DirectChannel");
        }

        using (var p2Scope = peer2.Services.CreateScope())
        {
            var p2Contacts = p2Scope.ServiceProvider.GetRequiredService<IPeerContactRepository>();
            (await p2Contacts.GetByPeerIdAsync(peer2.IdentityId, peer3.IdentityId).ConfigureAwait(false))
                .Should().BeNull("INT-FIX-01 must create zero spurious PendingApproval contact requests between non-contact group co-members");

            var p2Pins = p2Scope.ServiceProvider.GetRequiredService<IPeerIdentityKeyPinStore>();
            var wrongKey = IdentityKey.FromBytes(Enumerable.Repeat((byte)0x55, 32).ToArray());
            (await p2Pins.VerifyOrPinAsync(peer2.IdentityId, peer3.IdentityId, wrongKey, DateTimeOffset.UtcNow).ConfigureAwait(false))
                .Should().Be(IdentityPinOutcome.KeyMismatch, "Peer2 must cryptographically pin non-contact Peer3's IdentityKey");
        }

        await group.SetDisappearingTimerAndConvergeAsync(peer1, timerSeconds: 1u).ConfigureAwait(false);
        var ephemeralGroup = await group.BroadcastAndVerifyAsync(peer2, "Ephemeral group message").ConfigureAwait(false);
        await Task.Delay(1200).ConfigureAwait(false);
        await group.PurgeExpiredAndAssertAsync(
            (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            expectedPurgedIds: [ephemeralGroup],
            expectedSurvivingIds: [g1, g2, g3]).ConfigureAwait(false);
        await group.SetDisappearingTimerAndConvergeAsync(peer1, timerSeconds: null).ConfigureAwait(false);

        // =====================================================================
        // Phase 6: Peer4 onboarding, Peer2 <-> Peer4 handshake, Peer1 grants Peer2 Admin,
        //          Peer2 invites Peer4 post-genesis
        // =====================================================================
        var peer4 = await _topology.Persona("Peer4")
            .WithFileTransfersEnabled()
            .LinkedTo(relay1)
            .WithPublishedProfile("Architect", avatarSeed: 44)
            .BuildAsync().ConfigureAwait(false);

        await _topology.ConnectViaInviteUrlAsync(inviter: peer4, invitee: peer2, relay1, syncProfiles: true).ConfigureAwait(false);

        await group.PromoteToAdminAndConvergeAsync(actorAdmin: peer1, targetMember: peer2).ConfigureAwait(false);
        await group.InviteAndAcceptAsync(actorAdmin: peer2, invitee: peer4).ConfigureAwait(false);

        await group.BroadcastAndVerifyAsync(peer4, "Peer4 joined post-genesis!").ConfigureAwait(false);
        await group.BroadcastAndVerifyAsync(peer1, "Glad to have Peer4 aboard.").ConfigureAwait(false);

        // =====================================================================
        // Phase 7: Promoted Admin Peer2 evicts original creator Peer1, post-eviction chat,
        //          relay/ingress rejection of Peer1, & group-wide Peer4 profile availability
        // =====================================================================
        // Capture Peer1's identity key before eviction for pre-decrypt UNAUTHORIZED_GROUP check
        IdentityKey peer1IdentityKey;
        using (var p1Scope = peer1.Services.CreateScope())
        {
            peer1IdentityKey = (await p1Scope.ServiceProvider.GetRequiredService<ILocalIdentityKeyStore>()
                .GetIdentityPublicKeyAsync(peer1.IdentityId).ConfigureAwait(false))!;
        }

        await group.EvictAndConvergeAsync(actorAdmin: peer2, evictedMember: peer1).ConfigureAwait(false);

        await group.BroadcastAndVerifyAsync(peer2, "Post-eviction message from Peer2").ConfigureAwait(false);
        await group.BroadcastAndVerifyAsync(peer4, "Post-eviction message from Peer4").ConfigureAwait(false);

        // Peer1 must receive zero post-eviction messages
        using (var p1Scope = peer1.Services.CreateScope())
        {
            var p1Msgs = await p1Scope.ServiceProvider.GetRequiredService<IChatMessageRepository>()
                .GetByChannelIdAsync(group.ChannelId).ConfigureAwait(false);
            p1Msgs.Select(m => m.Content).Should().NotContain("Post-eviction message from Peer2");
            p1Msgs.Select(m => m.Content).Should().NotContain("Post-eviction message from Peer4");

            // Relay rejects evicted Peer1 FetchGroupState with uniform INVALID_ZK_PROOF mask
            var groupClient = p1Scope.ServiceProvider.GetRequiredService<IAnonymousGroupRelayClient>();
            var fakeProof = ZkPresentationBytes.FromSpan(new byte[64]);
            var fetchRes = await groupClient.FetchGroupStateAsync(group.ChannelId, relay1.Endpoint, fakeProof, default).ConfigureAwait(false);
            fetchRes.IsFailure.Should().BeTrue();
            fetchRes.Error!.Code.Should().Be("INVALID_ZK_PROOF");
        }

        // Peer2's ingress rejects an injected SenderKey frame from evicted Peer1 with UNAUTHORIZED_GROUP
        using (var p2Scope = peer2.Services.CreateScope())
        {
            var ingress = p2Scope.ServiceProvider.GetRequiredService<IInboundIngressPipeline>();
            var fakeSkEnvelope = new InboundGroupEnvelope(
                group.ChannelId,
                peer2.IdentityId,
                peer1.IdentityId,
                DeviceId.Primary,
                SenderKeyMessageBytes.FromBytes(new byte[48]),
                DateTimeOffset.UtcNow)
            {
                SenderCertificateIdentityKey = peer1IdentityKey
            };
            var rejectRes = await ingress.ProcessInboundAsync(fakeSkEnvelope).ConfigureAwait(false);
            rejectRes.IsFailure.Should().BeTrue();
            rejectRes.Error!.Code.Should().Be("UNAUTHORIZED_GROUP");
        }

        // Every remaining active member (including non-contact Peer3) has Peer4's profile & avatar
        await group.WaitForCoMemberProfilesAndAvatarsAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // =====================================================================
        // Phase 8: Peer5 approved introduction, pre-share group join (Choice a),
        //          Peer4 group file share & Peer5 late swarm download
        // =====================================================================
        var peer5 = await _topology.Persona("Peer5")
            .WithFileTransfersEnabled()
            .LinkedTo(relay1)
            .WithPublishedProfile("Operator", avatarSeed: 55)
            .BuildAsync().ConfigureAwait(false);

        await _topology.ConnectViaInviteUrlAsync(inviter: peer5, invitee: peer4, relay1, syncProfiles: true).ConfigureAwait(false);

        var pair25 = await DirectChatScenarioDriver.IntroduceAsync(
            relay1,
            introducer: peer4,
            targetToIntroduce: peer5,
            cardRecipient: peer2,
            targetApproves: true).ConfigureAwait(false);
        pair25.Should().NotBeNull("Peer5 approved introduction to Peer2");

        // Peer5 joins the group BEFORE Peer4 shares the file (Choice a)
        await group.InviteAndAcceptAsync(actorAdmin: peer2, invitee: peer5).ConfigureAwait(false);
        await group.BroadcastAndVerifyAsync(peer5, "Peer5 joined before file share!").ConfigureAwait(false);
        await group.WaitForCoMemberProfilesAndAvatarsAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        // Confirm evicted Peer1's profile credential is NOT in the active roster for Peer5
        using (var p5Scope = peer5.Services.CreateScope())
        {
            var p5ProfileRepo = p5Scope.ServiceProvider.GetRequiredService<IPeerProfileRepository>();
            (await p5ProfileRepo.GetByPeerIdAsync(peer5.IdentityId, peer1.IdentityId).ConfigureAwait(false))
                .Should().BeNull("evicted Peer1 must not appear in Peer5's synced co-member profiles");
        }

        // Peer4 shares a 1.5 MB two-file bundle to the group
        var transfer = await _topology.FileTransfer(
                sender: peer4,
                group.ChannelId,
                recipients: [peer2, peer3, peer5],
                _tempRoot,
                bundleName: "CoreReleaseBundle")
            .WithDeterministicFile("docs/architecture.bin", 900_000, seed: 401)
            .WithDeterministicFile("media/capture.bin", 600_000, seed: 402)
            .InitiateAsync().ConfigureAwait(false);

        await transfer.WaitForPendingOffersAsync(TimeSpan.FromSeconds(15), peer2, peer3, peer5).ConfigureAwait(false);

        // Evicted Peer1 never receives the file-share offer
        using (var p1Scope = peer1.Services.CreateScope())
        {
            var p1TransferRepo = p1Scope.ServiceProvider.GetRequiredService<ITransferSessionRepository>();
            (await p1TransferRepo.GetSessionByIdAsync(transfer.SessionId).ConfigureAwait(false))
                .Should().BeNull("evicted Peer1 must not receive group file transfer offers");
        }

        // Peer2 and Peer3 download 100% and become active seeders first
        await transfer.AcceptAndAwaitVerifiedSeedingAsync(TimeSpan.FromSeconds(30), peer2, peer3).ConfigureAwait(false);

        // Peer5 starts downloading LATE after Peer2 & Peer3 have already completed 100%
        await transfer.AcceptAndAwaitVerifiedSeedingAsync(TimeSpan.FromSeconds(30), peer5).ConfigureAwait(false);

        await transfer.StopSeedingAndAssertCleanTeardownAsync(relay1, peer2, peer3, peer4, peer5).ConfigureAwait(false);
    }

    private static async Task WaitForQueueDepthAsync(TestRelayServer relay, PublicIdentityId ownerId, int minDepth, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await relay.GetQueueDepthAsync(ownerId).ConfigureAwait(false) >= minDepth)
            {
                return;
            }
            await Task.Delay(50).ConfigureAwait(false);
        }

        throw new TimeoutException($"Timed out waiting for relay queue depth >= {minDepth} for {ownerId.Value}.");
    }
}
