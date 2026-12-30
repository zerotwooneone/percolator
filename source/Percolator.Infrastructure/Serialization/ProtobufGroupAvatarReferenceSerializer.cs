using Google.Protobuf;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Infrastructure2.Protos;
using Percolator.PluginSdk;

namespace Percolator.Infrastructure.Serialization;

/// <summary>
/// Protobuf adapter for <see cref="IGroupAvatarReferenceSerializer"/>. The serialized
/// form is <see cref="BlobReferenceProto"/> — the same wire shape used for peer-profile
/// avatar references — stored verbatim inside
/// <c>EncryptedGroupAvatar.SerializedReference</c> and sealed as the relay's opaque
/// avatar field.
/// </summary>
public sealed class ProtobufGroupAvatarReferenceSerializer : IGroupAvatarReferenceSerializer
{
    public DomainResult<byte[]> Serialize(BlobReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);

        var proto = new BlobReferenceProto
        {
            Id = reference.Id.HexDigest,
            CiphertextSha256 = ByteString.CopyFrom(reference.CiphertextSha256),
            EncryptionKey = ByteString.CopyFrom(reference.EncryptionKey),
            BaseNonce = ByteString.CopyFrom(reference.BaseNonce),
            PlaintextSizeBytes = reference.PlaintextSizeBytes,
            CiphertextSizeBytes = reference.CiphertextSizeBytes,
            MimeType = reference.MimeType ?? string.Empty,
            ExpiresAtUnixSeconds = reference.ExpiresAtUtc.ToUnixTimeSeconds(),
            StorageMode = (uint)reference.StorageMode
        };

        if (reference.RelayEndpointUri != null)
        {
            proto.RelayEndpointUri = reference.RelayEndpointUri;
        }

        if (reference.BlurHash != null)
        {
            proto.BlurHash = reference.BlurHash;
        }

        if (reference.InlineThumbnail != null)
        {
            proto.InlineThumbnail = ByteString.CopyFrom(reference.InlineThumbnail);
        }

        if (reference.Width.HasValue)
        {
            proto.Width = reference.Width.Value;
        }

        if (reference.Height.HasValue)
        {
            proto.Height = reference.Height.Value;
        }

        return DomainResult<byte[]>.Success(proto.ToByteArray());
    }

    public DomainResult<BlobReference> Deserialize(ReadOnlyMemory<byte> serializedReference)
    {
        if (serializedReference.IsEmpty)
        {
            return DomainResult<BlobReference>.Failure(new DomainError(
                "AVATAR_REFERENCE_DECODE_FAILED", "Avatar blob reference cannot be empty."));
        }

        try
        {
            var proto = BlobReferenceProto.Parser.ParseFrom(serializedReference.Span);
            var reference = new BlobReference
            {
                Id = new BlobId(proto.Id),
                CiphertextSha256 = proto.CiphertextSha256.ToByteArray(),
                EncryptionKey = proto.EncryptionKey.ToByteArray(),
                BaseNonce = proto.BaseNonce.ToByteArray(),
                PlaintextSizeBytes = proto.PlaintextSizeBytes,
                CiphertextSizeBytes = proto.CiphertextSizeBytes,
                MimeType = proto.MimeType,
                ExpiresAtUtc = DateTimeOffset.FromUnixTimeSeconds(proto.ExpiresAtUnixSeconds),
                StorageMode = (BlobStorageMode)proto.StorageMode,
                RelayEndpointUri = proto.HasRelayEndpointUri ? proto.RelayEndpointUri : null,
                BlurHash = proto.HasBlurHash ? proto.BlurHash : null,
                InlineThumbnail = proto.HasInlineThumbnail ? proto.InlineThumbnail.ToByteArray() : null,
                Width = proto.HasWidth ? proto.Width : null,
                Height = proto.HasHeight ? proto.Height : null
            };

            return DomainResult<BlobReference>.Success(reference);
        }
        catch (Exception ex)
        {
            return DomainResult<BlobReference>.Failure(new DomainError(
                "AVATAR_REFERENCE_DECODE_FAILED", $"Failed to decode avatar blob reference: {ex.Message}"));
        }
    }
}
