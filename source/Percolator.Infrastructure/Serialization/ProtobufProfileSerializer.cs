using Google.Protobuf;
using Percolator.Domain.Common;
using Percolator.Infrastructure2.Protos;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Infrastructure.Serialization;

public sealed class ProtobufProfileSerializer : IProfileMetadataSerializer
{
    public byte[] Serialize(ProfileMetadata metadata)
    {
        var proto = new ProfileMetadataPayloadProto
        {
            Revision = metadata.Revision,
            DisplayName = metadata.DisplayName ?? string.Empty
        };

        if (metadata.StatusBio != null)
        {
            proto.StatusBio = metadata.StatusBio;
        }

        if (metadata.AvatarBytes is { Length: > 0 })
        {
            proto.AvatarBytes = ByteString.CopyFrom(metadata.AvatarBytes);
        }

        if (metadata.AvatarReference != null)
        {
            proto.AvatarReference = ToProto(metadata.AvatarReference);
        }

        return proto.ToByteArray();
    }

    public DomainResult<ProfileMetadata> Deserialize(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return DomainResult<ProfileMetadata>.Failure(
                new DomainError("EMPTY_DATA", "Cannot deserialize empty profile metadata."));
        }

        try
        {
            var proto = ProfileMetadataPayloadProto.Parser.ParseFrom(data);
            BlobReference? avatarRef = proto.AvatarReference != null ? FromProto(proto.AvatarReference) : null;
            byte[]? avatarBytes = proto.HasAvatarBytes ? proto.AvatarBytes.ToByteArray() : null;

            return DomainResult<ProfileMetadata>.Success(new ProfileMetadata(
                proto.DisplayName,
                avatarBytes,
                proto.HasStatusBio ? proto.StatusBio : null,
                proto.Revision,
                avatarRef));
        }
        catch (Exception ex)
        {
            return DomainResult<ProfileMetadata>.Failure(
                new DomainError("DESERIALIZATION_FAILED", ex.Message));
        }
    }

    private static BlobReferenceProto ToProto(BlobReference b)
    {
        var proto = new BlobReferenceProto
        {
            Id = b.Id.HexDigest,
            CiphertextSha256 = ByteString.CopyFrom(b.CiphertextSha256),
            EncryptionKey = ByteString.CopyFrom(b.EncryptionKey),
            BaseNonce = ByteString.CopyFrom(b.BaseNonce),
            PlaintextSizeBytes = b.PlaintextSizeBytes,
            CiphertextSizeBytes = b.CiphertextSizeBytes,
            MimeType = b.MimeType ?? string.Empty,
            ExpiresAtUnixSeconds = b.ExpiresAtUtc.ToUnixTimeSeconds(),
            StorageMode = (uint)b.StorageMode
        };

        if (b.RelayEndpointUri != null)
        {
            proto.RelayEndpointUri = b.RelayEndpointUri;
        }

        if (b.BlurHash != null)
        {
            proto.BlurHash = b.BlurHash;
        }

        if (b.InlineThumbnail != null)
        {
            proto.InlineThumbnail = ByteString.CopyFrom(b.InlineThumbnail);
        }

        if (b.Waveform != null)
        {
            proto.Waveform = ByteString.CopyFrom(b.Waveform);
        }

        if (b.Width.HasValue)
        {
            proto.Width = b.Width.Value;
        }

        if (b.Height.HasValue)
        {
            proto.Height = b.Height.Value;
        }

        if (b.DurationSeconds.HasValue)
        {
            proto.DurationSeconds = b.DurationSeconds.Value;
        }

        return proto;
    }

    private static BlobReference FromProto(BlobReferenceProto p)
    {
        return new BlobReference
        {
            Id = new BlobId(p.Id),
            CiphertextSha256 = p.CiphertextSha256.ToByteArray(),
            EncryptionKey = p.EncryptionKey.ToByteArray(),
            BaseNonce = p.BaseNonce.ToByteArray(),
            PlaintextSizeBytes = p.PlaintextSizeBytes,
            CiphertextSizeBytes = p.CiphertextSizeBytes,
            MimeType = p.MimeType,
            ExpiresAtUtc = DateTimeOffset.FromUnixTimeSeconds(p.ExpiresAtUnixSeconds),
            StorageMode = (BlobStorageMode)p.StorageMode,
            RelayEndpointUri = p.HasRelayEndpointUri ? p.RelayEndpointUri : null,
            BlurHash = p.HasBlurHash ? p.BlurHash : null,
            InlineThumbnail = p.HasInlineThumbnail ? p.InlineThumbnail.ToByteArray() : null,
            Waveform = p.HasWaveform ? p.Waveform.ToByteArray() : null,
            Width = p.HasWidth ? p.Width : null,
            Height = p.HasHeight ? p.Height : null,
            DurationSeconds = p.HasDurationSeconds ? p.DurationSeconds : null
        };
    }
}
