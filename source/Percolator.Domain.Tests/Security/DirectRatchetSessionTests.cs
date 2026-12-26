using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Domain.Tests.TestDoubles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Tests.Security;

[TestFixture]
public class DirectRatchetSessionTests
{
    private DeterministicCryptoEngine _engine = null!;
    private PublicIdentityId _aliceId;
    private PublicIdentityId _bobId;
    private DeviceId _device1;
    private IdentityKey _aliceIdentityKey = null!;
    private IdentityKey _bobIdentityKey = null!;

    [SetUp]
    public void SetUp()
    {
        _engine = new DeterministicCryptoEngine();
        _aliceId = PublicIdentityId.New();
        _bobId = PublicIdentityId.New();
        _device1 = DeviceId.Primary;
        _aliceIdentityKey = IdentityKey.FromSpan(Enumerable.Repeat((byte)0xA1, 32).ToArray());
        _bobIdentityKey = IdentityKey.FromSpan(Enumerable.Repeat((byte)0xB1, 32).ToArray());
    }

    private static DhPublicKey Pub(byte fill) => DhPublicKey.FromSpan(Enumerable.Repeat(fill, 32).ToArray());

    private DirectRatchetSession CreateSession(
        uint sendingNextCounter = 0,
        byte[]? sendingChainKey = null,
        DhPublicKey? sendingRatchetPub = null,
        byte[]? sendingPrivateKey = null,
        uint previousSendingChainLength = 0,
        IReadOnlyList<ReceiverChainSnapshot>? receiverChains = null,
        DhPublicKey? initiatorBaseKey = null,
        RatchetSessionOrigin origin = RatchetSessionOrigin.LocalAcked)
    {
        var snapshot = new DirectRatchetSessionSnapshot(
            new byte[32],
            previousSendingChainLength,
            sendingRatchetPub != null || sendingChainKey != null || sendingPrivateKey != null
                ? new SenderChainSnapshot(sendingRatchetPub ?? Pub(0x55), sendingPrivateKey, sendingChainKey, sendingNextCounter)
                : null,
            receiverChains ?? [],
            _aliceIdentityKey,
            _bobIdentityKey,
            initiatorBaseKey ?? Pub(0x42),
            origin,
            PendingPreKey: null);

        return DirectRatchetSession.Rehydrate(_aliceId, _device1, _bobId, _device1, snapshot);
    }

    private static ReceiverChainSnapshot ReceiverChain(byte pubFill, uint nextCounter = 0, byte[]? chainKey = null, IReadOnlyList<SkippedMessageKeySnapshot>? skipped = null)
        => new(Pub(pubFill), chainKey ?? new byte[32], nextCounter, skipped ?? []);

    [Test]
    public void StepSendingChain_AdvancesSendingCounter_AndDerivesKey()
    {
        var session = CreateSession(sendingChainKey: new byte[32], sendingRatchetPub: Pub(0x55));

        var result = session.StepSendingChain(_engine);

        result.IsSuccess.Should().BeTrue();
        result.Value.MessageCounter.Should().Be(0);
        result.Value.Key.Should().NotBeNull();
        session.SendingCounter.Should().Be(1);
    }

    [Test]
    public void ConsumeReceivingKey_MatchingCounter_DerivesKeyDirectly()
    {
        var chainPub = Pub(0x10);
        var session = CreateSession(receiverChains: [ReceiverChain(0x10)]);

        var result = session.ConsumeReceivingKey(chainPub, 0, _engine);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        session.ReceivingCounter.Should().Be(1);
    }

    [Test]
    public void ConsumeReceivingKey_AheadOfCounter_StagesAndServesSkippedKeysOnce()
    {
        var chainPub = Pub(0x10);
        var session = CreateSession(receiverChains: [ReceiverChain(0x10)]);

        // Counter 2 arrives first -> counters 0 and 1 are staged on the live chain.
        var jump = session.ConsumeReceivingKey(chainPub, 2, _engine);

        jump.IsSuccess.Should().BeTrue();
        session.ReceivingCounter.Should().Be(3);
        session.SkippedKeyCount.Should().Be(2);

        var key0 = session.ConsumeReceivingKey(chainPub, 0, _engine);
        key0.IsSuccess.Should().BeTrue();
        key0.Value.Dispose();

        var key1 = session.ConsumeReceivingKey(chainPub, 1, _engine);
        key1.IsSuccess.Should().BeTrue();
        key1.Value.Dispose();

        // Consuming an already-popped skipped key fails closed (anti-replay).
        var replay = session.ConsumeReceivingKey(chainPub, 0, _engine);
        replay.IsFailure.Should().BeTrue();
        replay.Error.Code.Should().Be("DUPLICATE_MESSAGE");
    }

    [Test]
    public void ConsumeReceivingKey_BehindNextCounterWithoutStagedKey_ReturnsDuplicate()
    {
        var chainPub = Pub(0x10);
        var session = CreateSession(receiverChains: [ReceiverChain(0x10, nextCounter: 5)]);

        var result = session.ConsumeReceivingKey(chainPub, 3, _engine);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("DUPLICATE_MESSAGE");
    }

    [Test]
    public void ConsumeReceivingKey_UnknownSenderRatchetKey_ReturnsChainNotFound()
    {
        var session = CreateSession(receiverChains: [ReceiverChain(0x10)]);

        var result = session.ConsumeReceivingKey(Pub(0xEE), 0, _engine);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("RECEIVER_CHAIN_NOT_FOUND");
    }

    [Test]
    public void ConsumeReceivingKey_SkipThresholdExceeded_Fails()
    {
        var chainPub = Pub(0x10);
        var session = CreateSession(receiverChains: [ReceiverChain(0x10)]);

        var result = session.ConsumeReceivingKey(chainPub, DirectRatchetSession.MaxSkippedKeysPerChain + 1, _engine);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SKIP_THRESHOLD_EXCEEDED");
        session.ReceivingCounter.Should().Be(0);
    }

    [Test]
    public void ConsumeReceivingKey_ForwardJumpsExceeded_Fails()
    {
        var chainPub = Pub(0x10);
        var session = CreateSession(receiverChains: [ReceiverChain(0x10)]);

        var result = session.ConsumeReceivingKey(chainPub, DirectRatchetSession.MaxForwardJumps + 1, _engine);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("FORWARD_JUMPS_EXCEEDED");
    }

    [Test]
    public void ConsumeReceivingKey_SkippedCounterCollisionAcrossChains_ResolvesIndependently()
    {
        var epoch0Pub = Pub(0x10);
        var epoch1Pub = Pub(0x20);
        var session = CreateSession(receiverChains:
        [
            ReceiverChain(0x10, chainKey: Enumerable.Repeat((byte)0x10, 32).ToArray()),
            ReceiverChain(0x20, chainKey: Enumerable.Repeat((byte)0x20, 32).ToArray())
        ]);

        // Both chains stage counter 0..1 by jumping straight to counter 2.
        session.ConsumeReceivingKey(epoch0Pub, 2, _engine).IsSuccess.Should().BeTrue();
        session.ConsumeReceivingKey(epoch1Pub, 2, _engine).IsSuccess.Should().BeTrue();

        // The same skipped counter on different receiver chains resolves to distinct keys.
        var epoch0Key1 = session.ConsumeReceivingKey(epoch0Pub, 1, _engine);
        var epoch1Key1 = session.ConsumeReceivingKey(epoch1Pub, 1, _engine);

        epoch0Key1.IsSuccess.Should().BeTrue();
        epoch1Key1.IsSuccess.Should().BeTrue();
        epoch0Key1.Value.Span.ToArray().Should().NotBeEquivalentTo(epoch1Key1.Value.Span.ToArray());

        epoch0Key1.Value.Dispose();
        epoch1Key1.Value.Dispose();
    }

    [Test]
    public void StepDhRatchet_AdvancesRootKey_AndResetsCounters()
    {
        var session = CreateSession(
            sendingChainKey: new byte[32],
            sendingRatchetPub: Pub(0x55),
            sendingPrivateKey: new byte[32],
            receiverChains: [ReceiverChain(0x10)]);

        session.StepSendingChain(_engine);
        session.SendingCounter.Should().Be(1);

        var newRemotePub = Pub(0xBB);
        var dhResult = session.StepDhRatchet(newRemotePub, _engine);

        dhResult.IsSuccess.Should().BeTrue();
        session.SendingCounter.Should().Be(0);
        session.PreviousSendingChainLength.Should().Be(1);
        session.RemoteEphemeralPublicKey.Should().Be(newRemotePub);
        session.LocalEphemeralPublicKey.Should().NotBeNull();
    }

    [Test]
    public void StepDhRatchet_KeepsPriorReceiverChainsLive_ForDelayedOutOfOrderMessages()
    {
        var epoch0Pub = Pub(0x10);
        var epoch1Pub = Pub(0xBB);
        var session = CreateSession(
            sendingChainKey: new byte[32],
            sendingRatchetPub: Pub(0x55),
            sendingPrivateKey: new byte[32],
            receiverChains: [ReceiverChain(0x10)]);

        // Receive epoch-0 counter 0; counters 1 and 2 are delayed in transit.
        session.ConsumeReceivingKey(epoch0Pub, 0, _engine).Value.Dispose();

        // Epoch 1 arrives -> prior chain stays live (no PN staging needed).
        session.StepDhRatchet(epoch1Pub, _engine).IsSuccess.Should().BeTrue();

        // Delayed epoch-0 counter 2 still derives from the surviving chain.
        var delayed = session.ConsumeReceivingKey(epoch0Pub, 2, _engine);
        delayed.IsSuccess.Should().BeTrue();
        delayed.Value.Dispose();

        // The skipped epoch-0 counter 1 remains consumable on the same chain.
        var skipped = session.ConsumeReceivingKey(epoch0Pub, 1, _engine);
        skipped.IsSuccess.Should().BeTrue();
        skipped.Value.Dispose();
    }

    [Test]
    public void StepDhRatchet_EvictsOldestReceiverChainBeyondMax()
    {
        var session = CreateSession(
            sendingChainKey: new byte[32],
            sendingRatchetPub: Pub(0x55),
            sendingPrivateKey: new byte[32],
            receiverChains:
            [
                ReceiverChain(0x01),
                ReceiverChain(0x02),
                ReceiverChain(0x03),
                ReceiverChain(0x04),
                ReceiverChain(0x05)
            ]);

        var oldestPub = Pub(0x01);
        var newPub = Pub(0xFF);
        session.StepDhRatchet(newPub, _engine).IsSuccess.Should().BeTrue();

        var evicted = session.ConsumeReceivingKey(oldestPub, 0, _engine);
        evicted.IsFailure.Should().BeTrue();
        evicted.Error.Code.Should().Be("RECEIVER_CHAIN_NOT_FOUND");

        session.ConsumeReceivingKey(newPub, 0, _engine).IsSuccess.Should().BeTrue();
    }

    [Test]
    public void Clone_ConsumedKeysOnClone_DoNotMutateOriginal()
    {
        var chainPub = Pub(0x10);
        var session = CreateSession(receiverChains: [ReceiverChain(0x10)]);

        var clone = session.Clone();
        var cloneConsume = clone.ConsumeReceivingKey(chainPub, 2, _engine);
        cloneConsume.IsSuccess.Should().BeTrue();
        cloneConsume.Value.Dispose();
        clone.Dispose();

        // The stored session is untouched: no staged keys, counter still 0.
        session.ReceivingCounter.Should().Be(0);
        session.SkippedKeyCount.Should().Be(0);
        session.ConsumeReceivingKey(chainPub, 0, _engine).IsSuccess.Should().BeTrue();
    }

    [Test]
    public void BuildCanonicalAssociatedData_Produces104ByteLayout()
    {
        var header = new RatchetHeader(Pub(0x77), 0x01020304, 0x05060708);

        var aad = DirectRatchetSession.BuildCanonicalAssociatedData(_aliceIdentityKey, _bobIdentityKey, header);

        aad.Length.Should().Be(104);
        aad[..32].Should().BeEquivalentTo(_aliceIdentityKey.Span.ToArray(), opts => opts.WithStrictOrdering());
        aad[32..64].Should().BeEquivalentTo(_bobIdentityKey.Span.ToArray(), opts => opts.WithStrictOrdering());
        aad[64..96].Should().BeEquivalentTo(Pub(0x77).Span.ToArray(), opts => opts.WithStrictOrdering());
        aad[96..100].Should().BeEquivalentTo(new byte[] { 0x01, 0x02, 0x03, 0x04 }, opts => opts.WithStrictOrdering());
        aad[100..104].Should().BeEquivalentTo(new byte[] { 0x05, 0x06, 0x07, 0x08 }, opts => opts.WithStrictOrdering());
    }

    [Test]
    public void BuildCanonicalAssociatedData_DiffersUnderTampering()
    {
        var header = new RatchetHeader(Pub(0x77), 5, 2);
        var baseline = DirectRatchetSession.BuildCanonicalAssociatedData(_aliceIdentityKey, _bobIdentityKey, header);

        var tamperedCounter = DirectRatchetSession.BuildCanonicalAssociatedData(_aliceIdentityKey, _bobIdentityKey, header with { Counter = 6 });
        var tamperedPrevLen = DirectRatchetSession.BuildCanonicalAssociatedData(_aliceIdentityKey, _bobIdentityKey, header with { PreviousChainLength = 3 });
        var tamperedKey = DirectRatchetSession.BuildCanonicalAssociatedData(_aliceIdentityKey, _bobIdentityKey, new RatchetHeader(Pub(0x78), 5, 2));

        tamperedCounter.Should().NotBeEquivalentTo(baseline);
        tamperedPrevLen.Should().NotBeEquivalentTo(baseline);
        tamperedKey.Should().NotBeEquivalentTo(baseline);
    }

    [Test]
    public void Dispose_ZeroizesActiveSecretsAndSkippedKeys()
    {
        var session = CreateSession(
            sendingChainKey: new byte[32],
            sendingRatchetPub: Pub(0x55),
            receiverChains: [ReceiverChain(0x10)]);

        session.ConsumeReceivingKey(Pub(0x10), 2, _engine).Value.Dispose();
        session.SkippedKeyCount.Should().Be(2);

        session.Dispose();

        session.IsZeroized.Should().BeTrue();

        var stepResult = session.StepSendingChain(_engine);
        stepResult.IsFailure.Should().BeTrue();
        stepResult.Error.Code.Should().Be("INVALID_SESSION_STATE");
    }

    [Test]
    public void InitiateOutbound_And_InitiateInbound_DerivesMatchingInitialKeys()
    {
        // 1. Bob prepares his signed pre-key
        var (bobSignedPreKeyPriv, bobSignedPreKeyPub) = _engine.GenerateEphemeralKeyPair();
        var (_, bobPqPub) = _engine.GeneratePqPreKeyPair();
        var bobBundle = new PreKeyBundle(_device1, RegistrationId.GenerateRandom(), _bobIdentityKey, bobSignedPreKeyPub, DeviceLinkProof.FromSpan(new byte[64]), SignedPreKeyId.First, PqPreKeyId.First, bobPqPub, DeviceLinkProof.FromSpan(new byte[64]));

        // 2. Alice initiates outbound session
        var aliceResult = DirectRatchetSession.InitiateOutbound(_aliceId, _device1, _bobId, bobBundle, _aliceIdentityKey, _engine);
        aliceResult.IsSuccess.Should().BeTrue();
        using var aliceSession = aliceResult.Value;

        // 3. Alice steps her sending chain to derive the first message key
        var aliceStep = aliceSession.StepSendingChain(_engine);
        aliceStep.IsSuccess.Should().BeTrue();

        // 4. Bob receives Alice's initial message with Alice's ephemeral public key
        var bobResult = DirectRatchetSession.InitiateInbound(
            _bobId, _device1,
            _aliceId, _device1,
            _bobIdentityKey,
            _aliceIdentityKey,
            bobSignedPreKeyPriv,
            aliceSession.LocalEphemeralPublicKey!,
            _engine);

        bobResult.IsSuccess.Should().BeTrue();
        using var bobSession = bobResult.Value;

        // 5. Bob consumes the message key for counter 0 on Alice's ratchet key
        var bobStep = bobSession.ConsumeReceivingKey(aliceSession.LocalEphemeralPublicKey!, 0, _engine);
        bobStep.IsSuccess.Should().BeTrue();

        // 6. Assert mutual cryptographic convergence: Alice's message key == Bob's message key!
        aliceStep.Value.Key.Span.ToArray().Should().BeEquivalentTo(bobStep.Value.Span.ToArray());
    }

    [Test]
    public void InitiateOutbound_WithForgedSignedPreKeySignature_ReturnsInvalidSignatureError()
    {
        _engine.SignaturesAlwaysValid = false;
        var (_, bobSignedPreKeyPub) = _engine.GenerateEphemeralKeyPair();
        var forgedProof = DeviceLinkProof.FromSpan(new byte[64]);
        var (_, bobPqPub) = _engine.GeneratePqPreKeyPair();
        var bobBundle = new PreKeyBundle(_device1, RegistrationId.GenerateRandom(), _bobIdentityKey, bobSignedPreKeyPub, forgedProof, SignedPreKeyId.First, PqPreKeyId.First, bobPqPub, DeviceLinkProof.FromSpan(new byte[64]));

        var result = DirectRatchetSession.InitiateOutbound(_aliceId, _device1, _bobId, bobBundle, _aliceIdentityKey, _engine);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_SIGNED_PREKEY_SIGNATURE");
    }
}

