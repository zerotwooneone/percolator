using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Tests.TestDoubles;

namespace Percolator.Domain.Tests.Channels;

[TestFixture]
public sealed class GroupMemberProfileCredentialTests
{
    private DeterministicCryptoEngine _cryptoEngine = null!;
    private ChannelId _channelId;
    private PublicIdentityId _memberId;

    [SetUp]
    public void SetUp()
    {
        _cryptoEngine = new DeterministicCryptoEngine { SignaturesAlwaysValid = false };
        _channelId = ChannelId.New();
        _memberId = PublicIdentityId.New();
    }

    [Test]
    public void CreateSigned_And_VerifySignature_RoundTripsSuccessfully()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        var profileKey = Enumerable.Repeat((byte)0x42, 32).ToArray();

        using var cred = GroupMemberProfileCredential.CreateSigned(
            _channelId, _memberId, profileKey, pub, priv.Span, 3, _cryptoEngine);

        cred.VerifySignature(_channelId, _memberId, _cryptoEngine).Should().BeTrue();
    }

    [TestCase("WrongChannelId")]
    [TestCase("WrongMemberId")]
    [TestCase("MutatedProfileKey")]
    [TestCase("MutatedRevision")]
    [TestCase("MutatedSignature")]
    public void VerifySignature_WhenTampered_ReturnsFalse(string tamperMode)
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        var profileKey = Enumerable.Repeat((byte)0x42, 32).ToArray();

        using var signed = GroupMemberProfileCredential.CreateSigned(
            _channelId, _memberId, profileKey, pub, priv.Span, 3, _cryptoEngine);

        var verifyChannelId = tamperMode == "WrongChannelId" ? ChannelId.New() : _channelId;
        var verifyMemberId = tamperMode == "WrongMemberId" ? PublicIdentityId.New() : _memberId;

        var keyBytes = signed.ProfileKeySpan.ToArray();
        if (tamperMode == "MutatedProfileKey")
        {
            keyBytes[0] ^= 0xFF;
        }

        var revision = tamperMode == "MutatedRevision" ? 4u : signed.ProfileRevision;

        var sigBytes = signed.CredentialSignatureSpan.ToArray();
        if (tamperMode == "MutatedSignature")
        {
            sigBytes[0] ^= 0xFF;
        }

        using var candidate = new GroupMemberProfileCredential(keyBytes, pub, revision, sigBytes);
        candidate.VerifySignature(verifyChannelId, verifyMemberId, _cryptoEngine).Should().BeFalse();
    }

    [Test]
    public void Zeroize_ClearsKeyBytesAndThrowsObjectDisposedExceptionOnProfileKeySpan()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        var profileKey = Enumerable.Repeat((byte)0x42, 32).ToArray();

        var cred = GroupMemberProfileCredential.CreateSigned(
            _channelId, _memberId, profileKey, pub, priv.Span, 1, _cryptoEngine);

        cred.Zeroize();

        cred.IsDisposed.Should().BeTrue();
        Action act = () => _ = cred.ProfileKeySpan;
        act.Should().Throw<ObjectDisposedException>();
    }
}
