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
    public void EncryptAvatar_RoundTripsSerializedReference_AndMetadataFromPayload()
    {
        var reference = new Percolator.PluginSdk.BlobReference
        {
            Id = new Percolator.PluginSdk.BlobId("0123456789abcdef0123456789abcdef"),
            CiphertextSha256 = Enumerable.Repeat((byte)0x51, 32).ToArray(),
            EncryptionKey = Enumerable.Repeat((byte)0x52, 32).ToArray(),
            BaseNonce = Enumerable.Repeat((byte)0x53, 12).ToArray(),
            PlaintextSizeBytes = 2048,
            CiphertextSizeBytes = 2100,
            MimeType = "image/png",
            ExpiresAtUtc = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            StorageMode = Percolator.PluginSdk.BlobStorageMode.RelayHosted,
            RelayEndpointUri = "percolator://relay.test:5001",
            Width = 64,
            Height = 64
        };
        var serialized = new ProtobufGroupAvatarReferenceSerializer().Serialize(reference).Value!;
        var avatar = new EncryptedGroupAvatar(serialized, 2048, "image/png", 64, 64);

        var enc = _codec.EncryptAvatar(avatar, _blobKey, _channelId);

        enc.Length.Should().BeGreaterThan(12 + 16, "nonce + tag overhead must wrap the sealed reference");

        var dec = _codec.DecryptAvatar(enc, _blobKey, _channelId);
        dec.IsSuccess.Should().BeTrue(dec.Error.Description);
        dec.Value!.SerializedReference.Should().Equal(serialized);
        dec.Value.MimeType.Should().Be("image/png");
        dec.Value.PlaintextSizeBytes.Should().Be(2048);
        dec.Value.Width.Should().Be(64);
        dec.Value.Height.Should().Be(64);
    }

    [Test]
    public void EncryptAvatar_CrossSlotAad_FailsDecryption()
    {
        var reference = new Percolator.PluginSdk.BlobReference
        {
            Id = new Percolator.PluginSdk.BlobId("0123456789abcdef0123456789abcdef"),
            CiphertextSha256 = new byte[32],
            EncryptionKey = new byte[32],
            BaseNonce = new byte[12],
            PlaintextSizeBytes = 10,
            CiphertextSizeBytes = 10,
            MimeType = "image/jpeg",
            ExpiresAtUtc = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            StorageMode = Percolator.PluginSdk.BlobStorageMode.RelayHosted
        };
        var serialized = new ProtobufGroupAvatarReferenceSerializer().Serialize(reference).Value!;
        var enc = _codec.EncryptAvatar(
            new EncryptedGroupAvatar(serialized, 10, "image/jpeg", null, null), _blobKey, _channelId);

        _codec.DecryptAvatar(enc, _blobKey, ChannelId.New()).IsFailure.Should().BeTrue();
        _codec.DecryptDescription(enc, _blobKey, _channelId).IsFailure.Should().BeTrue();
        _codec.DecryptTitle(enc, _blobKey, _channelId).IsFailure.Should().BeTrue();
    }

    [Test]
    public void EncryptDescription_PadsToTitleBuckets_RoundTrips_AndRejectsCrossContext()
    {
        var enc = _codec.EncryptDescription("Release coordination channel", _blobKey, _channelId);

        enc.Length.Should().Be(284, "description shares the title's 256-byte padding bucket");
        var dec = _codec.DecryptDescription(enc, _blobKey, _channelId);
        dec.IsSuccess.Should().BeTrue();
        dec.Value.Should().Be("Release coordination channel");

        _codec.DecryptDescription(enc, _blobKey, ChannelId.New()).IsFailure.Should().BeTrue();
        _codec.DecryptTitle(enc, _blobKey, _channelId).IsFailure.Should().BeTrue();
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
