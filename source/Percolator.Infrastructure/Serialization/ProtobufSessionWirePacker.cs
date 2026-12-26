using Percolator.Application.Ingress;
using Percolator.Application.Ports;

namespace Percolator.Infrastructure.Serialization;

using System;
using Google.Protobuf;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;

public sealed class ProtobufSessionWirePacker : ISessionWirePacker
{
    public ReadOnlyMemory<byte> PackDirectRatchetMessage(RatchetHeader header, ReadOnlyMemory<byte> ciphertext)
    {
        var proto = new DirectSessionPackageProto
        {
            Header = new RatchetHeaderProto
            {
                RatchetPublicKey = ByteString.CopyFrom(header.EphemeralPublicKey.Span),
                Counter = header.Counter,
                PreviousChainLength = header.PreviousChainLength
            },
            Ciphertext = ByteString.CopyFrom(ciphertext.Span)
        };

        return proto.ToByteArray();
    }

    public ReadOnlyMemory<byte> PackGroupMessage(ChannelId channelId, SenderKeyMessageBytes senderKeyMessage)
    {
        // The native SenderKeyMessage wire format is self-contained: it carries its own
        // chain ID, iteration, ciphertext, and Ed25519 signature. No outer framing fields
        // beyond the conversation identifier are needed.
        var proto = new GroupSessionPackageProto
        {
            ConversationId = ByteString.CopyFrom(channelId.ToByteArray()),
            Ciphertext = ByteString.CopyFrom(senderKeyMessage.Span)
        };

        return proto.ToByteArray();
    }

    public ReadOnlyMemory<byte> PackHandshakeMessage(HandshakeHeader header, ReadOnlyMemory<byte> encryptedPayload)
    {
        var proto = new HandshakeInvitationPackageProto
        {
            InitiatorIdentityKey = ByteString.CopyFrom(header.SenderIdentityKey.Span),
            InitiatorEphemeralKey = ByteString.CopyFrom(header.SenderEphemeralKey.Span),
            SignedPrekeyId = header.SignedPreKeyId,
            PqPrekeyId = header.PqPreKeyId.Value,
            PqKemCiphertext = ByteString.CopyFrom(header.PqKemCiphertext.Span),
            SenderRegistrationId = header.SenderRegistrationId.Value
        };

        if (!encryptedPayload.IsEmpty)
        {
            proto.EncryptedPayload = ByteString.CopyFrom(encryptedPayload.Span);
        }

        if (header.OneTimePreKeyId.HasValue)
        {
            proto.OnetimePrekeyId = header.OneTimePreKeyId.Value;
        }

        return proto.ToByteArray();
    }

    public DomainResult<InboundDirectEnvelope> UnpackDirectRatchetMessage(
        ChannelId channelId,
        Domain.Identities.PublicIdentityId recipientId,
        Domain.Identities.PublicIdentityId senderId,
        DeviceId senderDeviceId,
        ReadOnlyMemory<byte> wireBytes,
        DateTimeOffset receivedAtUtc)
    {
        if (wireBytes.IsEmpty)
        {
            return DomainResult<InboundDirectEnvelope>.Failure(new DomainError("PACKER_EMPTY_PAYLOAD", "Wire bytes cannot be empty"));
        }

        try
        {
            var proto = DirectSessionPackageProto.Parser.ParseFrom(wireBytes.Span);
            if (proto.Header == null || proto.Header.RatchetPublicKey.Length != 32)
            {
                return DomainResult<InboundDirectEnvelope>.Failure(new DomainError("PACKER_INVALID_HEADER", "Direct session header missing or invalid DH key length"));
            }

            if (proto.Ciphertext.Length < 16)
            {
                return DomainResult<InboundDirectEnvelope>.Failure(new DomainError("PACKER_INVALID_CIPHERTEXT", "Direct session ciphertext is shorter than the AEAD tag."));
            }

            var dhKey = DhPublicKey.FromSpan(proto.Header.RatchetPublicKey.Span);
            var header = new RatchetHeader(dhKey, proto.Header.Counter, proto.Header.PreviousChainLength);
            var ciphertext = proto.Ciphertext.Memory;

            return DomainResult<InboundDirectEnvelope>.Success(new InboundDirectEnvelope(
                channelId,
                recipientId,
                senderId,
                senderDeviceId,
                header,
                ciphertext,
                receivedAtUtc));
        }
        catch (Exception ex)
        {
            return DomainResult<InboundDirectEnvelope>.Failure(new DomainError("PACKER_CORRUPT_WIRE", ex.Message));
        }
    }

    public DomainResult<InboundGroupEnvelope> UnpackGroupMessage(
        ChannelId channelId,
        Domain.Identities.PublicIdentityId recipientId,
        Domain.Identities.PublicIdentityId authorId,
        DeviceId authorDeviceId,
        ReadOnlyMemory<byte> wireBytes,
        DateTimeOffset receivedAtUtc)
    {
        if (wireBytes.IsEmpty)
        {
            return DomainResult<InboundGroupEnvelope>.Failure(new DomainError("PACKER_EMPTY_PAYLOAD", "Wire bytes cannot be empty"));
        }

        try
        {
            var proto = GroupSessionPackageProto.Parser.ParseFrom(wireBytes.Span);
            if (proto.ConversationId.Length != 16)
            {
                return DomainResult<InboundGroupEnvelope>.Failure(new DomainError("PACKER_INVALID_CONVERSATION", "Group session package is missing a 16-byte conversation id."));
            }

            if (proto.Ciphertext.IsEmpty)
            {
                return DomainResult<InboundGroupEnvelope>.Failure(new DomainError("PACKER_INVALID_CIPHERTEXT", "Group session ciphertext cannot be empty."));
            }

            return DomainResult<InboundGroupEnvelope>.Success(new InboundGroupEnvelope(
                channelId,
                recipientId,
                authorId,
                authorDeviceId,
                SenderKeyMessageBytes.FromSpan(proto.Ciphertext.Span),
                receivedAtUtc));
        }
        catch (Exception ex)
        {
            return DomainResult<InboundGroupEnvelope>.Failure(new DomainError("PACKER_CORRUPT_WIRE", ex.Message));
        }
    }

    public DomainResult<InboundHandshakeEnvelope> UnpackHandshakeMessage(
        Domain.Identities.PublicIdentityId recipientId,
        Domain.Identities.PublicIdentityId senderId,
        DeviceId senderDeviceId,
        ReadOnlyMemory<byte> wireBytes,
        DateTimeOffset receivedAtUtc,
        ChannelId? groupChannelId = null)
    {
        if (wireBytes.IsEmpty)
        {
            return DomainResult<InboundHandshakeEnvelope>.Failure(new DomainError("PACKER_EMPTY_PAYLOAD", "Wire bytes cannot be empty"));
        }

        try
        {
            var proto = HandshakeInvitationPackageProto.Parser.ParseFrom(wireBytes.Span);
            if (proto.InitiatorIdentityKey.Length != 32 || proto.InitiatorEphemeralKey.Length != 32 || proto.SignedPrekeyId == 0)
            {
                return DomainResult<InboundHandshakeEnvelope>.Failure(new DomainError("PACKER_INVALID_KEYS", "Invalid handshake key lengths or missing signed pre-key id"));
            }

            if (proto.PqPrekeyId == 0 || proto.PqKemCiphertext.Length != 1569)
            {
                return DomainResult<InboundHandshakeEnvelope>.Failure(new DomainError(
                    "PACKER_INVALID_PQ_PAYLOAD",
                    "Handshake is missing a valid PQ pre-key id or 1569-byte ML-KEM ciphertext."));
            }

            if (!proto.HasSenderRegistrationId || !new RegistrationId(proto.SenderRegistrationId).IsValid)
            {
                return DomainResult<InboundHandshakeEnvelope>.Failure(new DomainError(
                    "PACKER_MISSING_REGISTRATION_ID",
                    "Handshake is missing a valid sender registration id."));
            }

            var identityKey = IdentityKey.FromSpan(proto.InitiatorIdentityKey.Span);
            var ephemeralKey = DhPublicKey.FromSpan(proto.InitiatorEphemeralKey.Span);
            uint? opkId = proto.HasOnetimePrekeyId ? proto.OnetimePrekeyId : null;
            var encryptedPayload = proto.EncryptedPayload.Memory;

            return DomainResult<InboundHandshakeEnvelope>.Success(new InboundHandshakeEnvelope(
                recipientId,
                senderId,
                senderDeviceId,
                identityKey,
                ephemeralKey,
                proto.SignedPrekeyId,
                opkId,
                new PqPreKeyId(proto.PqPrekeyId),
                PqKemCiphertextBytes.FromSpan(proto.PqKemCiphertext.Span),
                encryptedPayload,
                receivedAtUtc,
                new RegistrationId(proto.SenderRegistrationId),
                GroupChannelId: groupChannelId));
        }
        catch (Exception ex)
        {
            return DomainResult<InboundHandshakeEnvelope>.Failure(new DomainError("PACKER_CORRUPT_WIRE", ex.Message));
        }
    }
}
