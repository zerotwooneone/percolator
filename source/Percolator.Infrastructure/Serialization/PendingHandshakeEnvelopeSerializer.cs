using Google.Protobuf;
using Percolator.Application.Ingress;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Infrastructure.Serialization;

/// <summary>
/// Storage-only protobuf serializer for quarantined <see cref="InboundHandshakeEnvelope"/>s.
/// Full-fidelity replacement for the legacy hand-rolled BinaryWriter blob, which silently
/// dropped RelayEndpoint, GroupChannelId, RecipientDeviceId, SenderCertificateIdentityKey,
/// ContentHint, and MessageType. Recipient/sender identity ids are NOT serialized here —
/// they are entity key columns on VaultPendingHandshakeEntity, supplied by the repository.
/// </summary>
internal static class PendingHandshakeEnvelopeSerializer
{
    public static byte[] Serialize(InboundHandshakeEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var proto = new PendingHandshakeEnvelopeProto
        {
            SenderDeviceId = envelope.SenderDeviceId.Value,
            SenderIdentityKey = ByteString.CopyFrom(envelope.SenderIdentityKey.Span),
            SenderEphemeralKey = ByteString.CopyFrom(envelope.SenderEphemeralKey.Span),
            SignedPreKeyId = envelope.SignedPreKeyId,
            PqPreKeyId = envelope.PqPreKeyId.Value,
            PqKemCiphertext = ByteString.CopyFrom(envelope.PqKemCiphertext.Span),
            EncryptedPayload = ByteString.CopyFrom(envelope.EncryptedPayload.Span),
            SenderRegistrationId = envelope.SenderRegistrationId.Value,
            ReceivedAtUnixMs = envelope.ReceivedAtUtc.ToUnixTimeMilliseconds(),
            ContentHint = envelope.ContentHint,
            MessageType = envelope.MessageType
        };

        if (envelope.OneTimePreKeyId.HasValue)
        {
            proto.OneTimePreKeyId = envelope.OneTimePreKeyId.Value;
        }

        if (envelope.RelayEndpoint != null)
        {
            proto.RelayEndpoint = envelope.RelayEndpoint.Value;
        }

        if (envelope.GroupChannelId.HasValue)
        {
            proto.GroupChannelId = ByteString.CopyFrom(envelope.GroupChannelId.Value.Value.ToByteArray());
        }

        if (envelope.RecipientDeviceId.HasValue)
        {
            proto.RecipientDeviceId = envelope.RecipientDeviceId.Value.Value;
        }

        if (envelope.SenderCertificateIdentityKey != null)
        {
            proto.SenderCertificateIdentityKey = ByteString.CopyFrom(envelope.SenderCertificateIdentityKey.Span);
        }

        if (!envelope.RelayIdentityId.HasValue)
        {
            throw new InvalidDataException("InboundHandshakeEnvelope.RelayIdentityId is required for quarantine persistence.");
        }

        proto.RelayIdentityId = ByteString.CopyFrom(envelope.RelayIdentityId.Value.ToByteArray());

        return proto.ToByteArray();
    }

    public static InboundHandshakeEnvelope Deserialize(
        PublicIdentityId recipientId,
        PublicIdentityId senderId,
        byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var proto = PendingHandshakeEnvelopeProto.Parser.ParseFrom(data);

        // encrypted_payload may legitimately be an empty-plaintext AEAD block, so it
        // cannot be presence-checked as a non-optional field; fixed-length keys and
        // ids can.
        if (proto.SenderDeviceId == 0 || proto.SenderIdentityKey.IsEmpty ||
            proto.SenderEphemeralKey.IsEmpty || proto.SignedPreKeyId == 0 ||
            proto.PqPreKeyId == 0 || proto.PqKemCiphertext.IsEmpty ||
            !new RegistrationId(proto.SenderRegistrationId).IsValid)
        {
            throw new InvalidDataException(
                "PendingHandshakeEnvelopeProto is missing a required field.");
        }

        ChannelId? groupChannelId = proto.HasGroupChannelId
            ? new ChannelId(new Guid(proto.GroupChannelId.ToByteArray()))
            : null;

        var envelope = new InboundHandshakeEnvelope(
            recipientId,
            senderId,
            new DeviceId(proto.SenderDeviceId),
            IdentityKey.FromSpan(proto.SenderIdentityKey.Span),
            DhPublicKey.FromSpan(proto.SenderEphemeralKey.Span),
            proto.SignedPreKeyId,
            proto.HasOneTimePreKeyId ? proto.OneTimePreKeyId : null,
            new PqPreKeyId(proto.PqPreKeyId),
            PqKemCiphertextBytes.FromSpan(proto.PqKemCiphertext.Span),
            proto.EncryptedPayload.ToByteArray(),
            DateTimeOffset.FromUnixTimeMilliseconds(proto.ReceivedAtUnixMs),
            new RegistrationId(proto.SenderRegistrationId),
            groupChannelId)
        {
            RelayEndpoint = proto.HasRelayEndpoint ? RelayEndpoint.Parse(proto.RelayEndpoint) : null,
            RecipientDeviceId = proto.HasRecipientDeviceId ? new DeviceId(proto.RecipientDeviceId) : null,
            SenderCertificateIdentityKey = proto.HasSenderCertificateIdentityKey
                ? IdentityKey.FromSpan(proto.SenderCertificateIdentityKey.Span)
                : null,
            ContentHint = (byte)proto.ContentHint,
            MessageType = (byte)proto.MessageType,
            RelayIdentityId = proto.RelayIdentityId.Length == 16
                ? PublicIdentityId.FromBytes(proto.RelayIdentityId.Span)
                : throw new InvalidDataException("PendingHandshakeEnvelopeProto.RelayIdentityId must be exactly 16 bytes.")
        };

        return envelope;
    }
}
