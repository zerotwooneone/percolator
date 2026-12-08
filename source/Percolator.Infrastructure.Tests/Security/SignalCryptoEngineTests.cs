namespace Percolator.Infrastructure.Tests.Security;

using System;
using System.Security.Cryptography;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Security;
using Signal.Interop;

[TestFixture]
public sealed class SignalCryptoEngineTests
{
    private readonly SignalCryptoEngine _engine = new(new CryptographyOptions());

    [Test]
    public void Ed25519_GenerateSignAndVerify_SucceedsAndRejectsTamperedMessage()
    {
        byte[] priv = new byte[32];
        byte[] pub = new byte[32];
        SignalCrypto.GenerateEd25519KeyPair(priv, pub);

        byte[] msg = "Percolator Identity Assertion Payload"u8.ToArray();
        byte[] sig = _engine.SignEd25519(priv, msg);
        sig.Length.Should().Be(64);

        var idKey = IdentityKey.FromSpan(pub);
        _engine.VerifyEd25519Signature(idKey, msg, sig).Should().BeTrue();

        // Tampered message should fail verification
        byte[] tamperedMsg = "Percolator Identity Assertion Tampered"u8.ToArray();
        _engine.VerifyEd25519Signature(idKey, tamperedMsg, sig).Should().BeFalse();

        // Corrupted signature should fail verification
        byte[] corruptedSig = (byte[])sig.Clone();
        corruptedSig[0] ^= 0xFF;
        _engine.VerifyEd25519Signature(idKey, msg, corruptedSig).Should().BeFalse();
    }

    [Test]
    public void Curve25519_DiffieHellman_MatchesRfc7748Vectors()
    {
        byte[] alicePriv = Convert.FromHexString("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
        byte[] alicePub = Convert.FromHexString("8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a");
        byte[] bobPriv = Convert.FromHexString("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
        byte[] bobPub = Convert.FromHexString("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f");
        byte[] expectedShared = Convert.FromHexString("4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742");

        var sharedAlice = _engine.ComputeDiffieHellman(alicePriv, bobPub);
        var sharedBob = _engine.ComputeDiffieHellman(bobPriv, alicePub);

        sharedAlice.Span.ToArray().Should().Equal(expectedShared);
        sharedBob.Span.ToArray().Should().Equal(expectedShared);
    }

    [Test]
    public void AesGcm_EncryptDecrypt_SucceedsAndRejectsBitflip()
    {
        byte[] key = new byte[32];
        RandomNumberGenerator.Fill(key);
        byte[] nonce = new byte[12];
        RandomNumberGenerator.Fill(nonce);
        byte[] plaintext = "Hello Secure Percolator Protocol Wire!"u8.ToArray();
        byte[] aad = "Additional Authenticated Data"u8.ToArray();

        byte[] encrypted = _engine.EncryptAesGcm(key, nonce, plaintext, aad);
        encrypted.Length.Should().Be(plaintext.Length + 16);

        byte[] decrypted = _engine.DecryptAesGcm(key, nonce, encrypted, aad);
        decrypted.Should().Equal(plaintext);

        // Bitflip should fail authentication tag check
        byte[] corrupted = (byte[])encrypted.Clone();
        corrupted[0] ^= 0x01;

        Action act = () => _engine.DecryptAesGcm(key, nonce, corrupted, aad);
        act.Should().Throw<AuthenticationTagMismatchException>();
    }

    [Test]
    public void MlKem1024_KeygenEncapsulateDecapsulate_RoundTripsSharedSecret()
    {
        var (privateKey, publicKey) = _engine.GeneratePqPreKeyPair();
        using (privateKey)
        {
            var (ciphertext, encapSecret) = _engine.PqKemEncapsulate(publicKey);
            using (encapSecret)
            {
                ciphertext.Span.Length.Should().Be(1569);
                encapSecret.Span.Length.Should().Be(32);

                var decapSecret = _engine.PqKemDecapsulate(privateKey, ciphertext);
                using (decapSecret)
                {
                    decapSecret.Span.ToArray().Should().Equal(encapSecret.Span.ToArray(),
                        "decapsulation with the correct private key must recover the encapsulated secret");
                }
            }
        }
    }

    [Test]
    public void MlKem1024_DecapsulateWithWrongPrivateKey_YieldsDifferentSecret()
    {
        var (correctPrivate, publicKey) = _engine.GeneratePqPreKeyPair();
        var (wrongPrivate, _) = _engine.GeneratePqPreKeyPair();
        using (correctPrivate)
        using (wrongPrivate)
        {
            var (ciphertext, encapSecret) = _engine.PqKemEncapsulate(publicKey);
            using (encapSecret)
            {
                // ML-KEM implicit rejection: no exception, but the shared secret must differ.
                var wrongSecret = _engine.PqKemDecapsulate(wrongPrivate, ciphertext);
                using (wrongSecret)
                {
                    wrongSecret.Span.ToArray().Should().NotEqual(encapSecret.Span.ToArray());
                }
            }
        }
    }

    [Test]
    public void PqxdhMasterSecret_SameInputsAgree_PqSecretChangesOutput()
    {
        Span<byte> dh1 = stackalloc byte[32]; RandomNumberGenerator.Fill(dh1);
        Span<byte> dh2 = stackalloc byte[32]; RandomNumberGenerator.Fill(dh2);
        Span<byte> dh3 = stackalloc byte[32]; RandomNumberGenerator.Fill(dh3);
        Span<byte> dh4 = stackalloc byte[32]; RandomNumberGenerator.Fill(dh4);
        Span<byte> ss = stackalloc byte[32]; RandomNumberGenerator.Fill(ss);

        using var first = _engine.DerivePqxdhMasterSecret(dh1, dh2, dh3, dh4, ss);
        using var second = _engine.DerivePqxdhMasterSecret(dh1, dh2, dh3, dh4, ss);
        first.Span.ToArray().Should().Equal(second.Span.ToArray(), "derivation is deterministic for identical inputs");

        Span<byte> ss2 = stackalloc byte[32]; RandomNumberGenerator.Fill(ss2);
        using var different = _engine.DerivePqxdhMasterSecret(dh1, dh2, dh3, dh4, ss2);
        different.Span.ToArray().Should().NotEqual(first.Span.ToArray(),
            "the PQ shared secret must be mixed into the output — a classical-only attacker cannot reproduce it");

        // Empty DH4 (no one-time pre-key) must also derive without error.
        using var noOpk = _engine.DerivePqxdhMasterSecret(dh1, dh2, dh3, default, ss);
        noOpk.Span.ToArray().Should().NotEqual(first.Span.ToArray());
    }
}
