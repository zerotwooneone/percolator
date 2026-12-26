namespace Percolator.Infrastructure.Tests.Packaging;

using System;
using FluentAssertions;
using Google.Protobuf;
using NUnit.Framework;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using Percolator.Infrastructure.Serialization;

[TestFixture]
public sealed class ProtobufSessionWirePackerTests
{
    private readonly ProtobufSessionWirePacker _packer = new();

    [Test]
    public void RoundtripDirectSession_PacksAndUnpacksCorrectly()
    {
        var dhKey = DhPublicKey.FromSpan(new byte[32]);
        var header = new RatchetHeader(dhKey, 5, 2);
        byte[] ciphertext = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

        var packed = _packer.PackDirectRatchetMessage(header, ciphertext);
        packed.Length.Should().BeGreaterThan(0);

        var channelId = new ChannelId(Guid.NewGuid());
        var recipientId = new Domain.Identities.PublicIdentityId(Guid.NewGuid());
        var senderId = new Domain.Identities.PublicIdentityId(Guid.NewGuid());
        var senderDeviceId = new DeviceId(1);
        var now = DateTimeOffset.UtcNow;

        var unpackResult = _packer.UnpackDirectRatchetMessage(
            channelId,
            recipientId,
            senderId,
            senderDeviceId,
            packed,
            now);

        unpackResult.IsSuccess.Should().BeTrue();
        var envelope = unpackResult.Value!;
        envelope.ChannelId.Should().Be(channelId);
        envelope.RecipientIdentityId.Should().Be(recipientId);
        envelope.SenderIdentityId.Should().Be(senderId);
        envelope.SenderDeviceId.Should().Be(senderDeviceId);
        envelope.Header.Counter.Should().Be(5);
        envelope.Header.PreviousChainLength.Should().Be(2);
        envelope.Ciphertext.ToArray().Should().Equal(ciphertext);
        envelope.ReceivedAtUtc.Should().Be(now);
    }

    [Test]
    public void GroupSessionPackage_RoundtripsSenderKeyMessage()
    {
        var channelId = new ChannelId(Guid.NewGuid());
        // The native SenderKeyMessage wire format is self-contained (chain ID, iteration,
        // ciphertext, and Ed25519 signature) — no outer framing beyond the conversation ID.
        var senderKeyMessage = SenderKeyMessageBytes.FromSpan(new byte[] { 10, 20, 30, 40, 50 });

        var packed = _packer.PackGroupMessage(channelId, senderKeyMessage);
        packed.Length.Should().BeGreaterThan(0);

        var recipientId = new Domain.Identities.PublicIdentityId(Guid.NewGuid());
        var authorId = new Domain.Identities.PublicIdentityId(Guid.NewGuid());
        var authorDeviceId = new DeviceId(2);
        var now = DateTimeOffset.UtcNow;

        var unpackResult = _packer.UnpackGroupMessage(
            channelId,
            recipientId,
            authorId,
            authorDeviceId,
            packed,
            now);

        unpackResult.IsSuccess.Should().BeTrue();
        var envelope = unpackResult.Value!;
        envelope.ChannelId.Should().Be(channelId);
        envelope.RecipientIdentityId.Should().Be(recipientId);
        envelope.AuthorIdentityId.Should().Be(authorId);
        envelope.AuthorDeviceId.Should().Be(authorDeviceId);
        envelope.SenderKeyMessage.Span.ToArray().Should().Equal(new byte[] { 10, 20, 30, 40, 50 });
    }

    private static HandshakeHeader BuildHandshakeHeader(byte[]? kemCiphertext = null, uint pqKeyId = 7u)
    {
        var ct = kemCiphertext ?? new byte[1569];
        new System.Security.Cryptography.RNGCryptoServiceProvider().GetBytes(ct);
        return new HandshakeHeader(
            IdentityKey.FromSpan(new byte[32]),
            DhPublicKey.FromSpan(new byte[32]),
            SignedPreKeyId: 3u,
            OneTimePreKeyId: 5u,
            new PqPreKeyId(pqKeyId),
            PqKemCiphertextBytes.FromSpan(ct),
            new RegistrationId(1u));
    }

    [Test]
    public void HandshakeMessage_RoundtripsPqPreKeyIdAndKemCiphertext()
    {
        var header = BuildHandshakeHeader();
        byte[] payload = [9, 8, 7, 6];

        var packed = _packer.PackHandshakeMessage(header, payload);

        var unpackResult = _packer.UnpackHandshakeMessage(
            new Domain.Identities.PublicIdentityId(Guid.NewGuid()),
            new Domain.Identities.PublicIdentityId(Guid.NewGuid()),
            new DeviceId(1),
            packed,
            DateTimeOffset.UtcNow);

        unpackResult.IsSuccess.Should().BeTrue();
        var envelope = unpackResult.Value!;
        envelope.PqPreKeyId.Should().Be(new PqPreKeyId(7u));
        envelope.PqKemCiphertext.Span.ToArray().Should().Equal(header.PqKemCiphertext.Span.ToArray());
        envelope.SignedPreKeyId.Should().Be(3u);
        envelope.OneTimePreKeyId.Should().Be(5u);
        envelope.EncryptedPayload.ToArray().Should().Equal(payload);
    }

    [Test]
    public void HandshakeMessage_MissingPqKeyId_RejectedAsInvalidPqPayload()
    {
        var header = BuildHandshakeHeader();
        var packed = _packer.PackHandshakeMessage(header, new byte[] { 1, 2, 3 });

        // Zero out the key id by re-packing with a tampered proto: simplest faithful
        // malformed wire is a hand-built proto missing field 6 entirely.
        var proto = HandshakeInvitationPackageProto.Parser.ParseFrom(packed.ToArray());
        proto.PqPrekeyId = 0;
        var tampered = proto.ToByteArray();

        var unpackResult = _packer.UnpackHandshakeMessage(
            new Domain.Identities.PublicIdentityId(Guid.NewGuid()),
            new Domain.Identities.PublicIdentityId(Guid.NewGuid()),
            new DeviceId(1),
            tampered,
            DateTimeOffset.UtcNow);

        unpackResult.IsFailure.Should().BeTrue();
        unpackResult.Error.Code.Should().Be("PACKER_INVALID_PQ_PAYLOAD");
    }

    [Test]
    public void HandshakeMessage_WrongKemCiphertextLength_RejectedAsInvalidPqPayload()
    {
        var header = BuildHandshakeHeader();
        var packed = _packer.PackHandshakeMessage(header, new byte[] { 1, 2, 3 });

        // Truncate the ciphertext to 1568 bytes — must be rejected before any crypto runs.
        var proto = HandshakeInvitationPackageProto.Parser.ParseFrom(packed.ToArray());
        proto.PqKemCiphertext = Google.Protobuf.ByteString.CopyFrom(new byte[1568]);
        var tampered = proto.ToByteArray();

        var unpackResult = _packer.UnpackHandshakeMessage(
            new Domain.Identities.PublicIdentityId(Guid.NewGuid()),
            new Domain.Identities.PublicIdentityId(Guid.NewGuid()),
            new DeviceId(1),
            tampered,
            DateTimeOffset.UtcNow);

        unpackResult.IsFailure.Should().BeTrue();
        unpackResult.Error.Code.Should().Be("PACKER_INVALID_PQ_PAYLOAD");
    }
}
