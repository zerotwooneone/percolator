using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security;
using Percolator.Domain.Tests.TestDoubles;

#pragma warning disable CA1859 // test helper returns concrete VO type

namespace Percolator.Domain.Tests.Security;

[TestFixture]
public sealed class X3dhAgreementTests
{
    private DeterministicCryptoEngine _cryptoEngine = null!;

    [SetUp]
    public void SetUp()
    {
        _cryptoEngine = new DeterministicCryptoEngine();
    }

    private static DeviceLinkProof FakeSign(byte[] message)
    {
        var sig = new byte[64];
        System.Security.Cryptography.SHA256.HashData(message, sig.AsSpan(0, 32));
        return DeviceLinkProof.FromBytesOwned(sig);
    }

    [Test]
    public void X3dh_WhenBothPartiesCompleteAgreementWithOneTimePreKey_DeriveIdenticalMasterSecret()
    {
        // Arrange
        // Alice (Initiator)
        Span<byte> aliceIdentityPriv = stackalloc byte[32];
        aliceIdentityPriv.Fill(10);
        Span<byte> aliceIdentityPub = stackalloc byte[32];
        aliceIdentityPub.Fill(110);
        var aliceIdPub = IdentityKey.FromSpan(aliceIdentityPub);

        // Bob (Receiver)
        Span<byte> bobIdentityPriv = stackalloc byte[32];
        bobIdentityPriv.Fill(20);
        Span<byte> bobIdentityPub = stackalloc byte[32];
        bobIdentityPub.Fill(120);
        var bobIdPub = IdentityKey.FromSpan(bobIdentityPub);

        Span<byte> bobSignedPreKeyPriv = stackalloc byte[32];
        bobSignedPreKeyPriv.Fill(30);
        Span<byte> bobSignedPreKeyPub = stackalloc byte[32];
        bobSignedPreKeyPub.Fill(130);
        var bobSpkPub = DhPublicKey.FromSpan(bobSignedPreKeyPub);

        Span<byte> bobOneTimePreKeyPriv = stackalloc byte[32];
        bobOneTimePreKeyPriv.Fill(40);
        Span<byte> bobOneTimePreKeyPub = stackalloc byte[32];
        bobOneTimePreKeyPub.Fill(140);
        var bobOpkPub = DhPublicKey.FromSpan(bobOneTimePreKeyPub);

        var (bobPqPriv, bobPqPub) = _cryptoEngine.GeneratePqPreKeyPair();

        var bobBundle = new PreKeyBundle(
            DeviceId.Primary,
            RegistrationId.GenerateRandom(),
            bobIdPub,
            bobSpkPub,
            DeviceLinkProof.FromSpan(new byte[64]),
            SignedPreKeyId.First,
            PqPreKeyId.First,
            bobPqPub,
            DeviceLinkProof.FromSpan(new byte[64]),
            bobOpkPub,
            OneTimePreKeyId: 42);

        // Act: Alice initiates
        var initiatorResult = X3dhAgreement.Initiate(
            aliceIdentityPriv,
            aliceIdPub,
            bobBundle,
            _cryptoEngine);

        Assert.That(initiatorResult.IsSuccess, Is.True);
        Assert.That(initiatorResult.Value.OneTimePreKeyIdUsed, Is.EqualTo(42u));
        Assert.That(initiatorResult.Value.PqPreKeyIdUsed, Is.EqualTo(PqPreKeyId.First));
        Assert.That(initiatorResult.Value.PqKemCiphertext, Is.Not.Null);

        // Act: Bob receives
        var receiverResult = X3dhAgreement.Receive(
            bobIdentityPriv,
            bobSignedPreKeyPriv,
            bobOneTimePreKeyPriv,
            bobPqPriv,
            initiatorResult.Value.InitiatorIdentityKey,
            initiatorResult.Value.EphemeralPublicKey,
            initiatorResult.Value.PqKemCiphertext,
            _cryptoEngine);

        // Assert: Both master secrets match exactly
        Assert.That(receiverResult.IsSuccess, Is.True);
        Assert.That(receiverResult.Value.Span.ToArray(), Is.EqualTo(initiatorResult.Value.MasterSecret.Span.ToArray()));
    }

    [Test]
    public void X3dh_WithoutOneTimePreKey_DerivesIdenticalMasterSecret()
    {
        // Arrange
        Span<byte> aliceIdentityPriv = stackalloc byte[32];
        aliceIdentityPriv.Fill(10);
        Span<byte> aliceIdentityPub = stackalloc byte[32];
        aliceIdentityPub.Fill(110);
        var aliceIdPub = IdentityKey.FromSpan(aliceIdentityPub);

        Span<byte> bobIdentityPriv = stackalloc byte[32];
        bobIdentityPriv.Fill(20);
        Span<byte> bobIdentityPub = stackalloc byte[32];
        bobIdentityPub.Fill(120);

        Span<byte> bobSignedPreKeyPriv = stackalloc byte[32];
        bobSignedPreKeyPriv.Fill(30);
        Span<byte> bobSignedPreKeyPub = stackalloc byte[32];
        bobSignedPreKeyPub.Fill(130);

        var (bobPqPriv, bobPqPub) = _cryptoEngine.GeneratePqPreKeyPair();

        var bobBundle = new PreKeyBundle(
            DeviceId.Primary,
            RegistrationId.GenerateRandom(),
            IdentityKey.FromSpan(bobIdentityPub),
            DhPublicKey.FromSpan(bobSignedPreKeyPub),
            DeviceLinkProof.FromSpan(new byte[64]),
            SignedPreKeyId.First,
            PqPreKeyId.First,
            bobPqPub,
            DeviceLinkProof.FromSpan(new byte[64]),
            OneTimePreKey: null,
            OneTimePreKeyId: 0);

        // Act
        var initiatorResult = X3dhAgreement.Initiate(aliceIdentityPriv, aliceIdPub, bobBundle, _cryptoEngine);
        var receiverResult = X3dhAgreement.Receive(
            bobIdentityPriv,
            bobSignedPreKeyPriv,
            ReadOnlySpan<byte>.Empty,
            bobPqPriv,
            initiatorResult.Value.InitiatorIdentityKey,
            initiatorResult.Value.EphemeralPublicKey,
            initiatorResult.Value.PqKemCiphertext,
            _cryptoEngine);

        // Assert
        Assert.That(initiatorResult.IsSuccess, Is.True);
        Assert.That(receiverResult.IsSuccess, Is.True);
        Assert.That(initiatorResult.Value.OneTimePreKeyIdUsed, Is.Null);
        Assert.That(receiverResult.Value.Span.ToArray(), Is.EqualTo(initiatorResult.Value.MasterSecret.Span.ToArray()));
    }

    [Test]
    public void X3dh_WhenSignedPreKeySignatureInvalid_ReturnsError()
    {
        // Arrange
        _cryptoEngine.SignaturesAlwaysValid = false;

        var (_, bobPqPub) = _cryptoEngine.GeneratePqPreKeyPair();
        var spkPubBytes = new byte[32];

        var bobBundle = new PreKeyBundle(
            DeviceId.Primary,
            RegistrationId.GenerateRandom(),
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(spkPubBytes),
            DeviceLinkProof.FromSpan(new byte[64]), // zero-filled SPK signature fails content check
            SignedPreKeyId.First,
            PqPreKeyId.First,
            bobPqPub,
            FakeSign(bobPqPub.ToArray()));

        // Act
        var result = X3dhAgreement.Initiate(new byte[32], IdentityKey.FromSpan(new byte[32]), bobBundle, _cryptoEngine);

        // Assert
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error.Code, Is.EqualTo("INVALID_SIGNED_PREKEY_SIGNATURE"));
    }

    [Test]
    public void X3dh_WhenPqPreKeySignatureInvalid_ReturnsError()
    {
        // Arrange
        _cryptoEngine.SignaturesAlwaysValid = false;

        var (_, bobPqPub) = _cryptoEngine.GeneratePqPreKeyPair();
        var spkPubBytes = new byte[32];

        var bobBundle = new PreKeyBundle(
            DeviceId.Primary,
            RegistrationId.GenerateRandom(),
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(spkPubBytes),
            FakeSign(spkPubBytes), // valid SPK signature content
            SignedPreKeyId.First,
            PqPreKeyId.First,
            bobPqPub,
            DeviceLinkProof.FromSpan(new byte[64])); // zero-filled PQ signature fails content check

        // Act
        var result = X3dhAgreement.Initiate(new byte[32], IdentityKey.FromSpan(new byte[32]), bobBundle, _cryptoEngine);

        // Assert
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error.Code, Is.EqualTo("INVALID_PQ_PREKEY_SIGNATURE"));
    }

    [Test]
    public void X3dh_WhenResponderUsesWrongPqPrivateKey_MasterSecretsDiffer()
    {
        // Arrange: ML-KEM implicit rejection — decapsulating with the wrong key yields a
        // different shared secret, so the master secrets diverge (downstream AEAD would fail).
        Span<byte> aliceIdentityPriv = stackalloc byte[32];
        aliceIdentityPriv.Fill(10);
        Span<byte> aliceIdentityPub = stackalloc byte[32];
        aliceIdentityPub.Fill(110);
        var aliceIdPub = IdentityKey.FromSpan(aliceIdentityPub);

        Span<byte> bobIdentityPriv = stackalloc byte[32];
        bobIdentityPriv.Fill(20);
        Span<byte> bobIdentityPub = stackalloc byte[32];
        bobIdentityPub.Fill(120);
        Span<byte> bobSignedPreKeyPriv = stackalloc byte[32];
        bobSignedPreKeyPriv.Fill(30);
        Span<byte> bobSignedPreKeyPub = stackalloc byte[32];
        bobSignedPreKeyPub.Fill(130);

        var (bobPqPriv, bobPqPub) = _cryptoEngine.GeneratePqPreKeyPair();
        var (wrongPqPriv, _) = _cryptoEngine.GeneratePqPreKeyPair();

        var bobBundle = new PreKeyBundle(
            DeviceId.Primary,
            RegistrationId.GenerateRandom(),
            IdentityKey.FromSpan(bobIdentityPub),
            DhPublicKey.FromSpan(bobSignedPreKeyPub),
            DeviceLinkProof.FromSpan(new byte[64]),
            SignedPreKeyId.First,
            PqPreKeyId.First,
            bobPqPub,
            DeviceLinkProof.FromSpan(new byte[64]));

        // Act
        var initiatorResult = X3dhAgreement.Initiate(aliceIdentityPriv, aliceIdPub, bobBundle, _cryptoEngine);
        Assert.That(initiatorResult.IsSuccess, Is.True);

        var correctReceiverResult = X3dhAgreement.Receive(
            bobIdentityPriv,
            bobSignedPreKeyPriv,
            ReadOnlySpan<byte>.Empty,
            bobPqPriv,
            initiatorResult.Value.InitiatorIdentityKey,
            initiatorResult.Value.EphemeralPublicKey,
            initiatorResult.Value.PqKemCiphertext,
            _cryptoEngine);

        var wrongKeyReceiverResult = X3dhAgreement.Receive(
            bobIdentityPriv,
            bobSignedPreKeyPriv,
            ReadOnlySpan<byte>.Empty,
            wrongPqPriv,
            initiatorResult.Value.InitiatorIdentityKey,
            initiatorResult.Value.EphemeralPublicKey,
            initiatorResult.Value.PqKemCiphertext,
            _cryptoEngine);

        // Assert
        Assert.That(correctReceiverResult.Value.Span.ToArray(), Is.EqualTo(initiatorResult.Value.MasterSecret.Span.ToArray()));
        Assert.That(wrongKeyReceiverResult.Value.Span.ToArray(), Is.Not.EqualTo(initiatorResult.Value.MasterSecret.Span.ToArray()));
    }
}
