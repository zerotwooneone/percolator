using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Domain.IntegrationTests.Builders;
using Percolator.Domain.IntegrationTests.TestDoubles;

namespace Percolator.Domain.IntegrationTests;

[TestFixture]
public sealed class AdvancedSessionScenarioTests
{
    private ScenarioCryptoEngine _engine = null!;

    [SetUp]
    public void SetUp()
    {
        _engine = new ScenarioCryptoEngine();
    }

    [Test]
    public void MaxSkipThreshold_Exceeded_RejectsWithoutDerivation_DoSDefense()
    {
        using var alice = ScenarioParticipant.Create("Alice", _engine);
        using var bob = ScenarioParticipant.Create("Bob", _engine);

        var (aliceSession, bobSession) = ScenarioSessionPairBuilder
            .Between(alice, bob, _engine)
            .ViaDirectX3dh();

        using (aliceSession)
        using (bobSession)
        {
            // Bob's receiving counter starts at 0.
            // Attacker or desynchronized peer claims to send counter 2001 (per-chain bound is 2000).
            const uint attackCounter = DirectRatchetSession.MaxSkippedKeysPerChain + 1;

            var result = bobSession.ConsumeReceivingKey(aliceSession.LocalEphemeralPublicKey, attackCounter, _engine);

            result.IsFailure.Should().BeTrue();
            result.Error.Code.Should().Be("SKIP_THRESHOLD_EXCEEDED");
            bobSession.ReceivingCounter.Should().Be(0, "Receiving counter must remain unchanged on rejected skip attempt.");
        }
    }

    [Test]
    public void SkippedKey_PerChainBound_RetainsAllWithinWindow_AndConsumedKeysAreSingleUse()
    {
        using var alice = ScenarioParticipant.Create("Alice", _engine);
        using var bob = ScenarioParticipant.Create("Bob", _engine);

        var (aliceSession, bobSession) = ScenarioSessionPairBuilder
            .Between(alice, bob, _engine)
            .ViaDirectX3dh();

        using (aliceSession)
        using (bobSession)
        {
            // Advance directly to counter 1050 (below the 2000 per-chain bound).
            // This stages skipped keys 0..1049 on the live receiver chain — no eviction.
            const uint targetCounter = 1050;
            var consumeResult = bobSession.ConsumeReceivingKey(aliceSession.LocalEphemeralPublicKey, targetCounter, _engine);
            consumeResult.IsSuccess.Should().BeTrue();
            using (consumeResult.Value) { }

            bobSession.ReceivingCounter.Should().Be(targetCounter + 1);
            bobSession.SkippedKeyCount.Should().Be((int)targetCounter);

            // Every staged key in the window remains retrievable.
            var retainedKey0 = bobSession.ConsumeReceivingKey(aliceSession.LocalEphemeralPublicKey, 0, _engine);
            retainedKey0.IsSuccess.Should().BeTrue("Key 0 should be retained in the bounded per-chain window.");
            retainedKey0.Value.Dispose();

            var retainedKey1049 = bobSession.ConsumeReceivingKey(aliceSession.LocalEphemeralPublicKey, 1049, _engine);
            retainedKey1049.IsSuccess.Should().BeTrue("Key 1049 should be retained in the bounded per-chain window.");
            retainedKey1049.Value.Dispose();

            // A consumed skipped key is single-use (anti-replay).
            var replay = bobSession.ConsumeReceivingKey(aliceSession.LocalEphemeralPublicKey, 0, _engine);
            replay.IsFailure.Should().BeTrue();
            replay.Error.Code.Should().Be("DUPLICATE_MESSAGE");
        }
    }

    [Test]
    public void MultiDevice_OneToNFanOut_IndependentRatcheting()
    {
        // -------------------------------------------------------------------------
        // 1. SETUP: Bob has Desktop (primary) and Mobile (secondary) devices
        // -------------------------------------------------------------------------
        using var alice = ScenarioParticipant.Create("Alice", _engine);
        using var bobDesktop = ScenarioParticipant.Create("Bob", _engine, DeviceId.Primary);
        using var bobMobile = bobDesktop.CreateAdditionalDevice("Mobile", new DeviceId(2), _engine);

        // Bob's devices share IdentityKey but have distinct DeviceIds and signed pre-keys
        bobDesktop.IdentityPublicKey.Should().Be(bobMobile.IdentityPublicKey);
        bobDesktop.DeviceId.Should().NotBe(bobMobile.DeviceId);

        // -------------------------------------------------------------------------
        // 2. ALICE ESTABLISHES SESSIONS TO BOTH OF BOB'S DEVICES
        // -------------------------------------------------------------------------
        var (aliceToDesktop, bobDesktopSession) = ScenarioSessionPairBuilder
            .Between(alice, bobDesktop, _engine)
            .ViaDirectX3dh();

        var (aliceToMobile, bobMobileSession) = ScenarioSessionPairBuilder
            .Between(alice, bobMobile, _engine)
            .ViaDirectX3dh();

        using (aliceToDesktop)
        using (bobDesktopSession)
        using (aliceToMobile)
        using (bobMobileSession)
        {
            // -------------------------------------------------------------------------
            // 3. FAN-OUT: Alice sends the same announcement to both devices
            // -------------------------------------------------------------------------
            const string broadcastContent = "Urgent: System upgrade at 22:00 UTC";

            var packetDesktop = WirePacketSimulator.PackDirect(aliceToDesktop, broadcastContent, _engine);
            var packetMobile = WirePacketSimulator.PackDirect(aliceToMobile, broadcastContent, _engine);

            // Both devices decrypt independently
            var textOnDesktop = WirePacketSimulator.UnpackDirect(bobDesktopSession, packetDesktop, _engine);
            var textOnMobile = WirePacketSimulator.UnpackDirect(bobMobileSession, packetMobile, _engine);

            textOnDesktop.Should().Be(broadcastContent);
            textOnMobile.Should().Be(broadcastContent);

            // -------------------------------------------------------------------------
            // 4. ASYMMETRIC REPLY: Mobile replies to Alice, causing DH ratchet step
            // -------------------------------------------------------------------------
            var mobileReplyPacket = WirePacketSimulator.PackDirect(bobMobileSession, "Acknowledged from Mobile.", _engine);
            var receivedOnAlice = WirePacketSimulator.UnpackDirect(aliceToMobile, mobileReplyPacket, _engine);
            receivedOnAlice.Should().Be("Acknowledged from Mobile.");

            // Alice's session to Desktop remains undisturbed
            aliceToDesktop.ReceivingCounter.Should().Be(0);
            aliceToMobile.ReceivingCounter.Should().Be(1);
        }
    }

    [Test]
    public void DirectRatchetSession_HydrationRoundTrip_PreservesRatchetingState()
    {
        using var alice = ScenarioParticipant.Create("Alice", _engine);
        using var bob = ScenarioParticipant.Create("Bob", _engine);

        var (aliceSession, bobSession) = ScenarioSessionPairBuilder
            .Between(alice, bob, _engine)
            .ViaDirectX3dh();

        using (bobSession)
        {
            // 1. Exchange 4 conversational turns
            for (int i = 0; i < 4; i++)
            {
                var msgA = $"Message {i} from Alice";
                var pA = WirePacketSimulator.PackDirect(aliceSession, msgA, _engine);
                WirePacketSimulator.UnpackDirect(bobSession, pA, _engine).Should().Be(msgA);

                var msgB = $"Reply {i} from Bob";
                var pB = WirePacketSimulator.PackDirect(bobSession, msgB, _engine);
                WirePacketSimulator.UnpackDirect(aliceSession, pB, _engine).Should().Be(msgB);
            }

            // 2. Capture snapshot of Alice's session state
            var snapshot = aliceSession.ExportSnapshot();

            // Zeroize old session (simulating app shutdown / memory eviction)
            aliceSession.Zeroize();
            aliceSession.IsZeroized.Should().BeTrue();

            // 3. Hydrate a brand new DirectRatchetSession from the snapshot
            using var hydratedAliceSession = DirectRatchetSession.Rehydrate(
                aliceSession.OwnerIdentityId,
                aliceSession.OwnerDeviceId,
                aliceSession.RemotePeerId,
                aliceSession.RemoteDeviceId,
                snapshot,
                aliceSession.Id);

            // 4. Continue communication seamlessly from hydrated session
            const string postHydrationMessage = "Turn 5 post-hydration message from Alice";
            var packetPostHydrate = WirePacketSimulator.PackDirect(hydratedAliceSession, postHydrationMessage, _engine);
            var unpackedByBob = WirePacketSimulator.UnpackDirect(bobSession, packetPostHydrate, _engine);

            unpackedByBob.Should().Be(postHydrationMessage);

            // Bob replies and hydrated Alice session decrypts cleanly
            const string bobFinalReply = "Session hydration verified successfully, Alice.";
            var packetBobFinal = WirePacketSimulator.PackDirect(bobSession, bobFinalReply, _engine);
            var unpackedByAlice = WirePacketSimulator.UnpackDirect(hydratedAliceSession, packetBobFinal, _engine);

            unpackedByAlice.Should().Be(bobFinalReply);
        }
    }
}
