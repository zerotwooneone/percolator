using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Domain.Tests.TestDoubles;

namespace Percolator.Domain.Tests.Security;

[TestFixture]
public sealed class ProfileDerivationTests
{
    private DeterministicCryptoEngine _cryptoEngine = null!;

    [SetUp]
    public void SetUp()
    {
        _cryptoEngine = new DeterministicCryptoEngine();
    }

    [Test]
    public void GenerateProfileKey_Returns32Bytes_AndZeroizesOnDispose()
    {
        ProfileKey profileKey;
        byte[] originalCopy;
        using (profileKey = ProfileKey.Generate())
        {
            Assert.That(profileKey.Length, Is.EqualTo(32));
            originalCopy = profileKey.ToArray();
            Assert.That(originalCopy, Is.Not.EqualTo(new byte[32]));
        }

        Assert.That(profileKey.Span.ToArray(), Is.EqualTo(new byte[32]));
    }

    [Test]
    public void Derivations_AreDeterministic_AndEnforceDomainSeparation()
    {
        var ikBytes = new byte[32];
        ikBytes[0] = 0xAA;
        var identityKey = IdentityKey.FromSpan(ikBytes);

        var privBytes = new byte[32];
        privBytes[0] = 0xBB;
        using var ownerPrivateKey = EphemeralPrivateKey.FromSpan(privBytes);

        var keyBytes = new byte[32];
        keyBytes[0] = 0x55;
        using var profileKey = ProfileKey.FromSpan(keyBytes);

        var locator1 = BlindedProfileLocator.Derive(identityKey, profileKey, _cryptoEngine);
        var locator2 = BlindedProfileLocator.Derive(identityKey, profileKey, _cryptoEngine);
        Assert.That(locator1, Is.EqualTo(locator2));

        var writeToken1 = ProfileWriteToken.Derive(ownerPrivateKey, profileKey, _cryptoEngine);
        var writeToken2 = ProfileWriteToken.Derive(ownerPrivateKey, profileKey, _cryptoEngine);
        Assert.That(writeToken1, Is.EqualTo(writeToken2));

        var deliveryToken1 = DeliveryToken.DeriveFromProfileKey(profileKey);
        var deliveryToken2 = DeliveryToken.DeriveFromProfileKey(profileKey);
        Assert.That(deliveryToken1, Is.EqualTo(deliveryToken2));

        using var avatarKey1 = AvatarKey.Derive(profileKey, _cryptoEngine);
        using var avatarKey2 = AvatarKey.Derive(profileKey, _cryptoEngine);
        Assert.That(avatarKey1, Is.EqualTo(avatarKey2));

        // Domain separation checks
        Assert.That(locator1.Span.ToArray(), Is.Not.EqualTo(writeToken1.Span.ToArray()));
        Assert.That(locator1.Span.ToArray(), Is.Not.EqualTo(deliveryToken1.Span.ToArray()));
        Assert.That(writeToken1.Span.ToArray(), Is.Not.EqualTo(deliveryToken1.Span.ToArray()));
        Assert.That(locator1.Span.ToArray(), Is.Not.EqualTo(avatarKey1.Span.ToArray()));
    }

    [Test]
    public void DeriveFromProfileKey_MatchesLibsignalKnownAnswerVectors()
    {
        // Known-answer vectors from libsignal profile_key.rs (ProfileKey::derive_access_key).
        AssertUak(
            "b95042a2c2d9e5b3bb09300ee408a172facd96e91b504e043a5a023dc4cff359",
            "24fb96d4a5e333e9d4451205b9e2faed");
        AssertUak(
            "26197b17e5a2c36d8c9518c35358f123c476000db6da7565c0d41f6674462c4d",
            "e895c30cf780757d22f7a179708b14a1");
    }

    private static void AssertUak(string profileKeyHex, string expectedUakHex)
    {
        using var profileKey = ProfileKey.FromSpan(Convert.FromHexString(profileKeyHex));
        using var uak = DeliveryToken.DeriveFromProfileKey(profileKey);

        Assert.That(uak.Length, Is.EqualTo(16));
        Assert.That(Convert.ToHexString(uak.Span).ToLowerInvariant(), Is.EqualTo(expectedUakHex));
    }

    [Test]
    public void AvatarKey_ZeroizesOnDispose()
    {
        AvatarKey avatarKey;
        using var profileKey = ProfileKey.Generate();
        using (avatarKey = AvatarKey.Derive(profileKey, _cryptoEngine))
        {
            Assert.That(avatarKey.Length, Is.EqualTo(32));
            Assert.That(avatarKey.Span.ToArray(), Is.Not.EqualTo(new byte[32]));
        }

        Assert.That(avatarKey.Span.ToArray(), Is.EqualTo(new byte[32]));
    }
}
