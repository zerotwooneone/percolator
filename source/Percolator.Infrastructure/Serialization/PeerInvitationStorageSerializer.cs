using Google.Protobuf;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Protos;

namespace Percolator.Infrastructure.Serialization;

/// <summary>
/// Storage-only protobuf serializer for <see cref="PeerInvitation"/> persisted on
/// PeerIntroductionConsentEntity.InvitationData. Replaces the previous wire
/// PeerInvitationWireDto + ProtobufPayloadSerializer path, which coupled DB
/// durability to a wire DTO and silently collapsed decode failures to null
/// (REPO-011). Fail-closed: any parse or domain-validation failure throws
/// <see cref="InvalidDataException"/>.
/// </summary>
internal static class PeerInvitationStorageSerializer
{
    public static byte[] Serialize(PeerInvitation invitation)
    {
        ArgumentNullException.ThrowIfNull(invitation);

        var proto = new PeerInvitationStorageProto
        {
            InviterIdentityId = ByteString.CopyFrom(invitation.InviterIdentityId.ToByteArray()),
            InviterIdentityKey = ByteString.CopyFrom(invitation.InviterIdentityKey.Span),
            RelayEndpoint = invitation.RelayEndpoint.Value,
            RelaySigningPublicKey = ByteString.CopyFrom(invitation.RelaySigningPublicKey.Span)
        };

        return proto.ToByteArray();
    }

    public static PeerInvitation Deserialize(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            throw new InvalidDataException("PeerInvitationStorageProto blob is empty.");
        }

        PeerInvitationStorageProto proto;
        try
        {
            proto = PeerInvitationStorageProto.Parser.ParseFrom(data);
        }
        catch (InvalidProtocolBufferException ex)
        {
            throw new InvalidDataException("Failed to parse PeerInvitationStorageProto.", ex);
        }

        if (proto.InviterIdentityId.Length != 16)
        {
            throw new InvalidDataException($"PeerInvitationStorageProto inviter_identity_id must be 16 bytes, got {proto.InviterIdentityId.Length}.");
        }

        if (proto.InviterIdentityKey.Length != 32)
        {
            throw new InvalidDataException($"PeerInvitationStorageProto inviter_identity_key must be 32 bytes, got {proto.InviterIdentityKey.Length}.");
        }

        if (proto.RelaySigningPublicKey.Length != 32)
        {
            throw new InvalidDataException($"PeerInvitationStorageProto relay_signing_public_key must be 32 bytes, got {proto.RelaySigningPublicKey.Length}.");
        }

        var endpointResult = RelayEndpoint.Create(proto.RelayEndpoint);
        if (endpointResult.IsFailure)
        {
            throw new InvalidDataException($"PeerInvitationStorageProto relay_endpoint is invalid: {endpointResult.Error.Description}");
        }

        var result = PeerInvitation.Create(
            PublicIdentityId.FromBytes(proto.InviterIdentityId.ToByteArray()),
            IdentityKey.FromBytes(proto.InviterIdentityKey.ToByteArray()),
            endpointResult.Value!,
            IdentityKey.FromBytes(proto.RelaySigningPublicKey.ToByteArray()));

        if (result.IsFailure)
        {
            throw new InvalidDataException($"PeerInvitationStorageProto failed domain validation: {result.Error.Description}");
        }

        return result.Value!;
    }
}
