using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Domain.Tests.TestDoubles;

namespace Percolator.Domain.Tests.Delivery;

[TestFixture]
public sealed class RelayHostedPreKeyBundleTests
{
    private DeterministicCryptoEngine _cryptoEngine = null!;
    private byte _pqSeed = 200;

    [SetUp]
    public void SetUp()
    {
        _cryptoEngine = new DeterministicCryptoEngine();
    }

    private HostedPqOneTimePreKey NewPqKey(uint keyId)
    {
        var pub = new byte[1569];
        pub.AsSpan().Fill(_pqSeed++);
        return new HostedPqOneTimePreKey(
            new PqPreKeyId(keyId),
            PqPreKeyPublicBytes.FromBytesOwned(pub),
            DeviceLinkProof.FromSpan(new byte[64]));
    }

    [Test]
    public void Create_And_ConsumeBundle_DispensesOneTimeKeys_AndFallsBackWhenExhausted()
    {
        // Arrange
        var routingToken = BlindedRoutingToken.New();
        var deviceId = DeviceId.Primary;
        var identityKey = IdentityKey.FromSpan(new byte[32]);
        var signedPreKey = DhPublicKey.FromSpan(new byte[32]);
        var signature = DeviceLinkProof.FromSpan(new byte[64]);

        var otpk1 = DhPublicKey.FromSpan(new byte[32]);
        var otpk2 = DhPublicKey.FromSpan(new byte[32]);
        var oneTimeKeys = new (uint, DhPublicKey)[]
        {
            (1u, otpk1),
            (2u, otpk2)
        };

        var pqLastResort = NewPqKey(100);
        var pqOtpk1 = NewPqKey(1);
        var pqOtpk2 = NewPqKey(2);
        var pqOneTimeKeys = new[] { pqOtpk1, pqOtpk2 };

        // Act: Create hosted bundle
        var createResult = RelayHostedPreKeyBundle.Create(
            routingToken,
            deviceId,
            identityKey,
            signedPreKey,
            signature,
            SignedPreKeyId.First,
            oneTimeKeys,
            pqLastResort,
            pqOneTimeKeys,
            RelayHostingPolicy.Default,
            _cryptoEngine);

        Assert.That(createResult.IsSuccess, Is.True);
        var bundle = createResult.Value;
        Assert.That(bundle.AvailableOneTimePreKeyCount, Is.EqualTo(2));
        Assert.That(bundle.AvailablePqOneTimePreKeyCount, Is.EqualTo(2));

        // Act: Consume first OTPK + PQOPK
        var consume1 = bundle.ConsumeBundle();
        Assert.That(consume1.IsSuccess, Is.True);
        Assert.That(consume1.Value.OneTimePreKey, Is.Not.Null);
        Assert.That(consume1.Value.OneTimePreKeyId, Is.EqualTo(1u));
        Assert.That(consume1.Value.PqPreKeyId, Is.EqualTo(new PqPreKeyId(1)));
        Assert.That(consume1.Value.PqPreKeyPublic, Is.EqualTo(pqOtpk1.PublicKey));
        Assert.That(bundle.AvailableOneTimePreKeyCount, Is.EqualTo(1));
        Assert.That(bundle.AvailablePqOneTimePreKeyCount, Is.EqualTo(1));

        // Act: Consume second OTPK + PQOPK
        var consume2 = bundle.ConsumeBundle();
        Assert.That(consume2.IsSuccess, Is.True);
        Assert.That(consume2.Value.OneTimePreKey, Is.Not.Null);
        Assert.That(consume2.Value.OneTimePreKeyId, Is.EqualTo(2u));
        Assert.That(consume2.Value.PqPreKeyId, Is.EqualTo(new PqPreKeyId(2)));
        Assert.That(bundle.AvailableOneTimePreKeyCount, Is.EqualTo(0));
        Assert.That(bundle.AvailablePqOneTimePreKeyCount, Is.EqualTo(0));

        // Act: Consume when exhausted -> fallback mode (no ECC OTPK, last-resort PQSPK retained)
        var consumeFallback = bundle.ConsumeBundle();
        Assert.That(consumeFallback.IsSuccess, Is.True);
        Assert.That(consumeFallback.Value.OneTimePreKey, Is.Null);
        Assert.That(consumeFallback.Value.OneTimePreKeyId, Is.EqualTo(0u));
        Assert.That(consumeFallback.Value.PqPreKeyId, Is.EqualTo(new PqPreKeyId(100)));
        Assert.That(consumeFallback.Value.PqPreKeyPublic, Is.EqualTo(pqLastResort.PublicKey));

        // Act: last-resort PQSPK is dispensed repeatedly without deletion
        var consumeFallbackAgain = bundle.ConsumeBundle();
        Assert.That(consumeFallbackAgain.IsSuccess, Is.True);
        Assert.That(consumeFallbackAgain.Value.PqPreKeyId, Is.EqualTo(new PqPreKeyId(100)));
    }

    [Test]
    public void Create_WhenAcceptingPreKeysIsDisabled_ReturnsError()
    {
        // Arrange
        var policy = new RelayHostingPolicy(enabledFeatures: RelayFeatureFlags.Profiles | RelayFeatureFlags.Blobs);
        var routingToken = BlindedRoutingToken.New();

        // Act
        var result = RelayHostedPreKeyBundle.Create(
            routingToken,
            DeviceId.Primary,
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(new byte[32]),
            DeviceLinkProof.FromSpan(new byte[64]),
            SignedPreKeyId.First,
            [],
            NewPqKey(100),
            [],
            policy,
            _cryptoEngine);

        // Assert
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error.Code, Is.EqualTo("RELAY_PREKEYS_REJECTED"));
    }

    private static DeviceLinkProof FakeSign(byte[] message)
    {
        var sig = new byte[64];
        System.Security.Cryptography.SHA256.HashData(message, sig.AsSpan(0, 32));
        return DeviceLinkProof.FromBytesOwned(sig);
    }

    [Test]
    public void Create_WhenPqLastResortSignatureInvalid_ReturnsError()
    {
        // Arrange: valid SPK signature content so verification reaches the PQ path
        _cryptoEngine.SignaturesAlwaysValid = false;
        var spkBytes = new byte[32];

        // Act
        var result = RelayHostedPreKeyBundle.Create(
            BlindedRoutingToken.New(),
            DeviceId.Primary,
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(spkBytes),
            FakeSign(spkBytes),
            SignedPreKeyId.First,
            [],
            NewPqKey(100), // zero-filled PQ signature fails content check
            [],
            RelayHostingPolicy.Default,
            _cryptoEngine);

        // Assert
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error.Code, Is.EqualTo("INVALID_PQ_PREKEY_SIGNATURE"));
    }

    [Test]
    public void ReplenishPqOneTimePreKeys_OverCapacity_EvictsOldestWithinCap()
    {
        // Arrange: Policy with limit of 2 PQOPKs
        var policy = new RelayHostingPolicy(maxOneTimePreKeysPerIdentity: 2);

        var bundle = RelayHostedPreKeyBundle.Create(
            BlindedRoutingToken.New(),
            DeviceId.Primary,
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(new byte[32]),
            DeviceLinkProof.FromSpan(new byte[64]),
            SignedPreKeyId.First,
            [],
            NewPqKey(100),
            [NewPqKey(1)],
            policy,
            _cryptoEngine).Value;

        // Act: replenish 2 more (total 3, exceeds cap of 2) — oldest (id 1) evicts, newest-wins.
        var result = bundle.ReplenishPqOneTimePreKeys(
            [NewPqKey(2), NewPqKey(3)],
            policy,
            _cryptoEngine);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(bundle.AvailablePqOneTimePreKeyCount, Is.EqualTo(2));
        Assert.That(bundle.PqOneTimePreKeys.Select(k => k.KeyId), Is.EqualTo(new[] { new PqPreKeyId(2), new PqPreKeyId(3) }));
    }

    [Test]
    public void ReplenishPqOneTimePreKeys_WhenSignatureInvalid_RejectsBatch()
    {
        // Arrange
        _cryptoEngine.SignaturesAlwaysValid = false;
        var spkBytes = new byte[32];

        var lastResortPub = NewPqKey(100).PublicKey;
        var validLastResort = new HostedPqOneTimePreKey(
            new PqPreKeyId(100),
            lastResortPub,
            FakeSign(lastResortPub.ToArray()));

        var bundle = RelayHostedPreKeyBundle.Create(
            BlindedRoutingToken.New(),
            DeviceId.Primary,
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(spkBytes),
            FakeSign(spkBytes),
            SignedPreKeyId.First,
            [],
            validLastResort,
            [],
            RelayHostingPolicy.Default,
            _cryptoEngine).Value;

        // Act: PQOPK batch carries a zero-filled (invalid) signature
        var result = bundle.ReplenishPqOneTimePreKeys(
            [NewPqKey(1)],
            RelayHostingPolicy.Default,
            _cryptoEngine);

        // Assert
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error.Code, Is.EqualTo("INVALID_PQ_PREKEY_SIGNATURE"));
        Assert.That(bundle.AvailablePqOneTimePreKeyCount, Is.EqualTo(0));
    }

    [Test]
    public void Create_WhenQuotaExceeded_ReturnsQuotaExceededError()
    {
        // Arrange: Policy with limit of 2 OTPKs
        var policy = new RelayHostingPolicy(maxOneTimePreKeysPerIdentity: 2);
        var routingToken = BlindedRoutingToken.New();

        var oneTimeKeys = new (uint, DhPublicKey)[]
        {
            (1u, DhPublicKey.FromSpan(new byte[32])),
            (2u, DhPublicKey.FromSpan(new byte[32])),
            (3u, DhPublicKey.FromSpan(new byte[32]))
        };

        // Act
        var result = RelayHostedPreKeyBundle.Create(
            routingToken,
            DeviceId.Primary,
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(new byte[32]),
            DeviceLinkProof.FromSpan(new byte[64]),
            SignedPreKeyId.First,
            oneTimeKeys,
            NewPqKey(100),
            [],
            policy,
            _cryptoEngine);

        // Assert
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error.Code, Is.EqualTo("PREKEY_QUOTA_EXCEEDED"));
    }

    [Test]
    public void ReplenishOneTimePreKeys_OverCapacity_EvictsOldestWithinCap()
    {
        // Arrange: Policy with limit of 2 OTPKs
        var policy = new RelayHostingPolicy(maxOneTimePreKeysPerIdentity: 2);
        var routingToken = BlindedRoutingToken.New();

        var bundle = RelayHostedPreKeyBundle.Create(
            routingToken,
            DeviceId.Primary,
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(new byte[32]),
            DeviceLinkProof.FromSpan(new byte[64]),
            SignedPreKeyId.First,
            [(1u, DhPublicKey.FromSpan(new byte[32]))],
            NewPqKey(100),
            [],
            policy,
            _cryptoEngine).Value;

        // Act: Replenish 2 more (total 3, exceeds limit of 2) — the oldest
        // unconsumed key (id 1) evicts so the newest keys are hosted.
        var result = bundle.ReplenishOneTimePreKeys(
            [(2u, DhPublicKey.FromSpan(new byte[32])), (3u, DhPublicKey.FromSpan(new byte[32]))],
            policy);

        // Assert
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(bundle.AvailableOneTimePreKeyCount, Is.EqualTo(2));
        Assert.That(bundle.OneTimePreKeys.Select(k => k.KeyId), Is.EqualTo(new[] { 2u, 3u }));
    }

    [Test]
    public void ReplenishOneTimePreKeys_BatchLargerThanCap_ReturnsQuotaExceededError()
    {
        // Arrange: Policy with limit of 2 OTPKs
        var policy = new RelayHostingPolicy(maxOneTimePreKeysPerIdentity: 2);
        var routingToken = BlindedRoutingToken.New();

        var bundle = RelayHostedPreKeyBundle.Create(
            routingToken,
            DeviceId.Primary,
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(new byte[32]),
            DeviceLinkProof.FromSpan(new byte[64]),
            SignedPreKeyId.First,
            [(1u, DhPublicKey.FromSpan(new byte[32]))],
            NewPqKey(100),
            [],
            policy,
            _cryptoEngine).Value;

        // Act: a single incoming batch that alone exceeds the cap still rejects.
        var result = bundle.ReplenishOneTimePreKeys(
            [(2u, DhPublicKey.FromSpan(new byte[32])),
             (3u, DhPublicKey.FromSpan(new byte[32])),
             (4u, DhPublicKey.FromSpan(new byte[32]))],
            policy);

        // Assert
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error.Code, Is.EqualTo("PREKEY_QUOTA_EXCEEDED"));
        Assert.That(bundle.AvailableOneTimePreKeyCount, Is.EqualTo(1));
    }
}
