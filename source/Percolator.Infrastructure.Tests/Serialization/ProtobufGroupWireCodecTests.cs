using FluentAssertions;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Serialization;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Infrastructure.Tests.Serialization;

[TestFixture]
public class ProtobufGroupWireCodecTests
{
    private SignalCryptoEngine _cryptoEngine = null!;
    private ProtobufGroupWireCodec _codec = null!;
    private BlobKey _blobKey = null!;
    private ChannelId _channelId;

    [SetUp]
    public void SetUp()
    {
        _cryptoEngine = new SignalCryptoEngine(new CryptographyOptions());
        _codec = new ProtobufGroupWireCodec(_cryptoEngine);
        _blobKey = BlobKey.FromSpan(Enumerable.Repeat((byte)0x3A, 32).ToArray());
        _channelId = ChannelId.New();
    }

    [TearDown]
    public void TearDown() => _blobKey.Dispose();

    [Test]
    public void EncryptTitle_PadsTo256ByteBuckets_AndRoundTrips()
    {
        var shortEnc = _codec.EncryptTitle("a", _blobKey, _channelId);
        var longerEnc = _codec.EncryptTitle("hello world", _blobKey, _channelId);

        shortEnc.Length.Should().Be(284);
        longerEnc.Length.Should().Be(284);
        _codec.DecryptTitle(shortEnc, _blobKey, _channelId).Value.Should().Be("a");
        _codec.DecryptTitle(longerEnc, _blobKey, _channelId).Value.Should().Be("hello world");
    }

    [TestCase(null)]
    [TestCase(3600u)]
    public void EncryptDisappearingTimer_ConstantLength_AndRoundTrips(uint? timerSeconds)
    {
        var enc = _codec.EncryptDisappearingTimer(timerSeconds, _blobKey, _channelId);

        enc.Length.Should().Be(33);
        var dec = _codec.DecryptDisappearingTimer(enc, _blobKey, _channelId);
        dec.IsSuccess.Should().BeTrue();
        dec.Value.Should().Be(timerSeconds);
    }

    [Test]
    public void EncryptMemberProfile_CrossSlotAad_FailsDecryption()
    {
        var memberId = PublicIdentityId.New();
        var memberCipher = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x11, 65).ToArray());
        var otherCipher = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x22, 65).ToArray());
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        using (priv)
        {
            var cred = GroupMemberProfileCredential.CreateSigned(
                _channelId, memberId, Enumerable.Repeat((byte)0x44, 32).ToArray(),
                IdentityKey.FromSpan(pubRaw.Span), priv.Span, 2, _cryptoEngine);

            var enc = _codec.EncryptMemberProfile(cred, _blobKey, _channelId, memberCipher);
            enc.Length.Should().Be(160);

            _codec.DecryptMemberProfile(enc, _blobKey, _channelId, memberCipher).IsSuccess.Should().BeTrue();
            _codec.DecryptMemberProfile(enc, _blobKey, _channelId, otherCipher).Error!.Code.Should().Be("MEMBER_PROFILE_DECODE_FAILED");
            _codec.DecryptDisappearingTimer(enc, _blobKey, _channelId).IsFailure.Should().BeTrue();
        }
    }

    [Test]
    public void VerifyAndDeserializeSignedChangeActions_VerifiesRelaySignature()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        using (priv)
        {
            var relayPub = IdentityKey.FromSpan(pubRaw.Span);
            var actor = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x01, 65).ToArray());
            var target = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x02, 65).ToArray());
            var applied = new RelayAppliedMutation(
                GroupLedgerMutationKind.DeleteMember, new EpochNumber(1), new EpochNumber(2), actor, target);
            var actions = _codec.SerializeChangeActions(applied);

            var payload = new byte[20 + actions.Length];
            _channelId.TryWriteBytes(payload.AsSpan(0, 16));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(16, 4), 2u);
            actions.Span.CopyTo(payload.AsSpan(20));
            var sig = _cryptoEngine.SignEd25519(priv.Span, payload);

            var change = new Infrastructure.Serialization.GroupWire.GroupChange
            {
                Actions = Google.Protobuf.ByteString.CopyFrom(actions.Span),
                ServerSignature = Google.Protobuf.ByteString.CopyFrom(sig)
            };
            var signedBytes = SignedGroupChangeBytes.FromSpan(Google.Protobuf.MessageExtensions.ToByteArray(change));

            var verified = _codec.VerifyAndDeserializeSignedChangeActions(signedBytes, _channelId, relayPub, _cryptoEngine);
            verified.IsSuccess.Should().BeTrue();
            verified.Value!.MutationKind.Should().Be(GroupLedgerMutationKind.DeleteMember);
            verified.Value.TargetCiphertext.Should().Be(target);

            var wrongChannel = _codec.VerifyAndDeserializeSignedChangeActions(signedBytes, ChannelId.New(), relayPub, _cryptoEngine);
            wrongChannel.Error!.Code.Should().Be("INVALID_SERVER_SIGNATURE");
        }
    }

    [Test]
    public void SerializeChangeActions_AbsentNewRole_DeserializesToNullNotSentinel()
    {
        var actor = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x01, 65).ToArray());
        var applied = new RelayAppliedMutation(
            GroupLedgerMutationKind.ModifyTitle, new EpochNumber(3), new EpochNumber(4), actor);

        var doc = _codec.DeserializeChangeActions(_codec.SerializeChangeActions(applied));

        doc.IsSuccess.Should().BeTrue();
        doc.Value!.NewRole.Should().BeNull("an absent new_role must not collapse into a role-0 sentinel");
        doc.Value.TargetCiphertext.Should().BeNull();
    }

    [Test]
    public void SerializeChangeActions_PresentNewRole_RoundTrips()
    {
        var actor = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x01, 65).ToArray());
        var target = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x02, 65).ToArray());
        var applied = new RelayAppliedMutation(
            GroupLedgerMutationKind.ModifyRole, new EpochNumber(3), new EpochNumber(4), actor,
            target, ChannelRole.Admin);

        var doc = _codec.DeserializeChangeActions(_codec.SerializeChangeActions(applied));

        doc.IsSuccess.Should().BeTrue();
        doc.Value!.NewRole.Should().Be(ChannelRole.Admin);
        doc.Value.TargetCiphertext.Should().Be(target);
    }

    [Test]
    public void EncryptTitle_PaddingBucketInvariance_ProducesIdenticalCiphertextLengths()
    {
        var enc1 = _codec.EncryptTitle("a", _blobKey, _channelId);
        var enc2 = _codec.EncryptTitle("hello world", _blobKey, _channelId);

        enc1.Length.Should().Be(enc2.Length);
        enc1.Length.Should().Be(284);
    }

    [TestCase("WrongChannel")]
    [TestCase("TitleToTimer")]
    [TestCase("ProfileSwappedMember")]
    public void Decrypt_WhenAadCrossContext_Fails(string mode)
    {
        if (mode == "WrongChannel")
        {
            var enc = _codec.EncryptTitle("Secret", _blobKey, _channelId);
            _codec.DecryptTitle(enc, _blobKey, ChannelId.New()).IsFailure.Should().BeTrue();
        }
        else if (mode == "TitleToTimer")
        {
            var enc = _codec.EncryptTitle("Secret", _blobKey, _channelId);
            _codec.DecryptDisappearingTimer(enc, _blobKey, _channelId).IsFailure.Should().BeTrue();
        }
        else
        {
            var memberId = PublicIdentityId.New();
            var memberCipher = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x11, 65).ToArray());
            var otherCipher = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x22, 65).ToArray());
            var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
            using (priv)
            {
                var cred = GroupMemberProfileCredential.CreateSigned(
                    _channelId, memberId, Enumerable.Repeat((byte)0x44, 32).ToArray(),
                    IdentityKey.FromSpan(pubRaw.Span), priv.Span, 1, _cryptoEngine);
                var enc = _codec.EncryptMemberProfile(cred, _blobKey, _channelId, memberCipher);
                _codec.DecryptMemberProfile(enc, _blobKey, _channelId, otherCipher).IsFailure.Should().BeTrue();
            }
        }
    }

    [Test]
    public void DecryptMemberProfile_WhenProfileRevisionZero_ReturnsDecodeFailed()
    {
        var memberCipher = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x11, 65).ToArray());
        var plaintext = new byte[132];
        // profileRevision at offset 64..68 is 0 (big-endian)
        var nonce = new byte[12];
        var aad = new byte[16 + 14 + 65];
        _channelId.TryWriteBytes(aad.AsSpan(0, 16));
        "member-profile"u8.CopyTo(aad.AsSpan(16, 14));
        memberCipher.Span.CopyTo(aad.AsSpan(30, 65));

        var ciphertext = _cryptoEngine.EncryptAesGcm(_blobKey.Span, nonce, plaintext, aad);
        var packed = new byte[12 + ciphertext.Length];
        nonce.CopyTo(packed, 0);
        ciphertext.CopyTo(packed, 12);

        var result = _codec.DecryptMemberProfile(EncryptedFieldBytes.FromSpan(packed), _blobKey, _channelId, memberCipher);
        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("MEMBER_PROFILE_DECODE_FAILED");
    }
}
