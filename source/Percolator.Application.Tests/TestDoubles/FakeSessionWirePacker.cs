using System.Buffers.Binary;
using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class FakeSessionWirePacker : ISessionWirePacker
{
    public ReadOnlyMemory<byte> PackDirectRatchetMessage(RatchetHeader header, ReadOnlyMemory<byte> ciphertext)
    {
        // Header: EphemeralPublicKey (32) + Counter (4) + PreviousChainLength (4) + Ciphertext
        var result = new byte[40 + ciphertext.Length];
        header.EphemeralPublicKey.Span.CopyTo(result.AsSpan(0, 32));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(32, 4), header.Counter);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(36, 4), header.PreviousChainLength);
        ciphertext.Span.CopyTo(result.AsSpan(40));
        return result;
    }

    public ReadOnlyMemory<byte> PackGroupMessage(ChannelId channelId, SenderKeyMessageBytes senderKeyMessage)
    {
        return senderKeyMessage.Span.ToArray();
    }

    public ReadOnlyMemory<byte> PackHandshakeMessage(HandshakeHeader header, ReadOnlyMemory<byte> encryptedPayload)
    {
        // Format: SenderIdentityKey (32) + SenderEphemeralKey (32) + SignedPreKeyId (4) + HasOneTimePreKey (1) + [OneTimePreKeyId (4)] + PqPreKeyId (4) + PqKemCiphertext (1569) + SenderRegistrationId (4) + Payload
        bool hasOpk = header.OneTimePreKeyId.HasValue;
        int headerLen = 32 + 32 + 4 + 1 + (hasOpk ? 4 : 0) + 4 + 1569 + 4;
        var result = new byte[headerLen + encryptedPayload.Length];

        header.SenderIdentityKey.Span.CopyTo(result.AsSpan(0, 32));
        header.SenderEphemeralKey.Span.CopyTo(result.AsSpan(32, 32));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(64, 4), header.SignedPreKeyId);
        result[68] = (byte)(hasOpk ? 1 : 0);

        int pqOffset = 69;
        if (hasOpk)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(69, 4), header.OneTimePreKeyId!.Value);
            pqOffset = 73;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(pqOffset, 4), header.PqPreKeyId.Value);
        header.PqKemCiphertext.Span.CopyTo(result.AsSpan(pqOffset + 4, 1569));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(pqOffset + 4 + 1569, 4), header.SenderRegistrationId.Value);

        encryptedPayload.Span.CopyTo(result.AsSpan(pqOffset + 4 + 1569 + 4));
        return result;
    }

    public DomainResult<InboundDirectEnvelope> UnpackDirectRatchetMessage(
        ChannelId channelId,
        PublicIdentityId recipientId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        ReadOnlyMemory<byte> wireBytes,
        DateTimeOffset receivedAtUtc)
    {
        if (wireBytes.Length < 40)
        {
            return DomainResult<InboundDirectEnvelope>.Failure(new DomainError("CORRUPT_WIRE", "Payload too short"));
        }

        var keySpan = wireBytes.Slice(0, 32).Span;
        if (!DhPublicKey.TryFromSpan(keySpan, out var dhKey) || dhKey is null)
        {
            return DomainResult<InboundDirectEnvelope>.Failure(new DomainError("INVALID_KEY", "Invalid DH key"));
        }

        uint counter = BinaryPrimitives.ReadUInt32LittleEndian(wireBytes.Slice(32, 4).Span);
        uint previousChainLength = BinaryPrimitives.ReadUInt32LittleEndian(wireBytes.Slice(36, 4).Span);
        var header = new RatchetHeader(dhKey, counter, previousChainLength);
        var ciphertext = wireBytes.Slice(40);

        return DomainResult<InboundDirectEnvelope>.Success(new InboundDirectEnvelope(
            channelId,
            recipientId,
            senderId,
            senderDeviceId,
            header,
            ciphertext,
            receivedAtUtc));
    }

    public DomainResult<InboundGroupEnvelope> UnpackGroupMessage(
        ChannelId channelId,
        PublicIdentityId recipientId,
        PublicIdentityId authorId,
        DeviceId authorDeviceId,
        ReadOnlyMemory<byte> wireBytes,
        DateTimeOffset receivedAtUtc)
    {
        if (wireBytes.Length == 0)
        {
            return DomainResult<InboundGroupEnvelope>.Failure(new DomainError("CORRUPT_WIRE", "Sender key message cannot be empty"));
        }

        SenderKeyMessageBytes senderKeyMessage;
        try
        {
            senderKeyMessage = SenderKeyMessageBytes.FromSpan(wireBytes.Span);
        }
        catch (ArgumentException ex)
        {
            return DomainResult<InboundGroupEnvelope>.Failure(new DomainError("CORRUPT_WIRE", ex.Message));
        }

        return DomainResult<InboundGroupEnvelope>.Success(new InboundGroupEnvelope(
            channelId,
            recipientId,
            authorId,
            authorDeviceId,
            senderKeyMessage,
            receivedAtUtc));
    }

    public DomainResult<InboundHandshakeEnvelope> UnpackHandshakeMessage(
        PublicIdentityId recipientId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        ReadOnlyMemory<byte> wireBytes,
        DateTimeOffset receivedAtUtc,
        ChannelId? groupChannelId = null)
    {
        if (wireBytes.Length < 69)
        {
            return DomainResult<InboundHandshakeEnvelope>.Failure(new DomainError("CORRUPT_WIRE", "Payload too short for handshake header"));
        }

        if (!IdentityKey.TryFromSpan(wireBytes.Slice(0, 32).Span, out var ik) || ik is null)
        {
            return DomainResult<InboundHandshakeEnvelope>.Failure(new DomainError("INVALID_KEY", "Invalid sender identity key"));
        }

        if (!DhPublicKey.TryFromSpan(wireBytes.Slice(32, 32).Span, out var ek) || ek is null)
        {
            return DomainResult<InboundHandshakeEnvelope>.Failure(new DomainError("INVALID_KEY", "Invalid ephemeral DH key"));
        }

        uint spkId = BinaryPrimitives.ReadUInt32LittleEndian(wireBytes.Slice(64, 4).Span);
        bool hasOpk = wireBytes.Span[68] == 1;

        uint? opkId = null;
        int pqOffset = 69;

        if (hasOpk)
        {
            if (wireBytes.Length < 73)
            {
                return DomainResult<InboundHandshakeEnvelope>.Failure(new DomainError("CORRUPT_WIRE", "Payload too short for one-time prekey ID"));
            }

            opkId = BinaryPrimitives.ReadUInt32LittleEndian(wireBytes.Slice(69, 4).Span);
            pqOffset = 73;
        }

        if (wireBytes.Length < pqOffset + 4 + 1569 + 4)
        {
            return DomainResult<InboundHandshakeEnvelope>.Failure(new DomainError("CORRUPT_WIRE", "Payload too short for PQ prekey material"));
        }

        var pqPreKeyId = new PqPreKeyId(BinaryPrimitives.ReadUInt32LittleEndian(wireBytes.Slice(pqOffset, 4).Span));
        var pqCiphertext = PqKemCiphertextBytes.FromSpan(wireBytes.Slice(pqOffset + 4, 1569).Span);
        var registrationId = new RegistrationId(BinaryPrimitives.ReadUInt32LittleEndian(wireBytes.Slice(pqOffset + 4 + 1569, 4).Span));
        var encryptedPayload = wireBytes.Slice(pqOffset + 4 + 1569 + 4);

        return DomainResult<InboundHandshakeEnvelope>.Success(new InboundHandshakeEnvelope(
            recipientId,
            senderId,
            senderDeviceId,
            ik,
            ek,
            spkId,
            opkId,
            pqPreKeyId,
            pqCiphertext,
            encryptedPayload,
            receivedAtUtc,
            registrationId,
            GroupChannelId: groupChannelId));
    }
}
