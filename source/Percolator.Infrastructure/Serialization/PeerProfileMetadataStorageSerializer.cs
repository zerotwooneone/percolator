using Google.Protobuf;
using Percolator.Infrastructure.Protos;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Infrastructure.Serialization;

/// <summary>
/// Storage-only protobuf serializer for peer profile metadata and avatar blob
/// references persisted by SqlitePeerProfileRepository. Replaces the previous
/// System.Text.Json columns, which were lossy-on-error (parse failures silently
/// collapsed to empty metadata) and inconsistent with the rest of the storage
/// layer. Deliberately does NOT reuse the wire ProfileMetadataPayloadProto —
/// wire and storage formats evolve independently, and storage needs proto3
/// 'optional' presence so nullable fields round-trip exactly.
/// </summary>
internal static class PeerProfileMetadataStorageSerializer
{
    public static byte[] SerializeMetadata(ProfileMetadata metadata)
    {
        var proto = new PeerProfileMetadataProto
        {
            DisplayName = metadata.DisplayName,
            Revision = metadata.Revision
        };

        if (metadata.StatusBio != null)
        {
            proto.StatusBio = metadata.StatusBio;
        }

        if (metadata.AvatarBytes != null)
        {
            proto.AvatarBytes = ByteString.CopyFrom(metadata.AvatarBytes);
        }

        if (metadata.AvatarReference != null)
        {
            proto.AvatarReference = ToProto(metadata.AvatarReference);
        }

        return proto.ToByteArray();
    }

    public static ProfileMetadata DeserializeMetadata(byte[]? blob)
    {
        if (blob == null || blob.Length == 0)
        {
            return new ProfileMetadata(string.Empty, null, null, 0);
        }

        var proto = PeerProfileMetadataProto.Parser.ParseFrom(blob);

        return new ProfileMetadata(
            proto.DisplayName,
            proto.HasAvatarBytes ? proto.AvatarBytes.ToByteArray() : null,
            proto.HasStatusBio ? proto.StatusBio : null,
            proto.Revision,
            proto.AvatarReference != null ? FromProto(proto.AvatarReference) : null);
    }

    public static byte[] SerializeAvatarReference(BlobReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return ToProto(reference).ToByteArray();
    }

    public static BlobReference DeserializeAvatarReference(byte[] blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        return FromProto(PeerProfileBlobReferenceProto.Parser.ParseFrom(blob));
    }

    private static PeerProfileBlobReferenceProto ToProto(BlobReference b)
    {
        var proto = new PeerProfileBlobReferenceProto
        {
            Id = b.Id.HexDigest,
            CiphertextSha256 = ByteString.CopyFrom(b.CiphertextSha256),
            EncryptionKey = ByteString.CopyFrom(b.EncryptionKey),
            BaseNonce = ByteString.CopyFrom(b.BaseNonce),
            PlaintextSizeBytes = b.PlaintextSizeBytes,
            CiphertextSizeBytes = b.CiphertextSizeBytes,
            ExpiresAtUnixSeconds = b.ExpiresAtUtc.ToUnixTimeSeconds(),
            StorageMode = (uint)b.StorageMode
        };

        if (!string.IsNullOrEmpty(b.MimeType))
        {
            proto.MimeType = b.MimeType;
        }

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

    private static BlobReference FromProto(PeerProfileBlobReferenceProto p)
    {
        return new BlobReference
        {
            Id = new BlobId(p.Id),
            CiphertextSha256 = p.CiphertextSha256.ToByteArray(),
            EncryptionKey = p.EncryptionKey.ToByteArray(),
            BaseNonce = p.BaseNonce.ToByteArray(),
            PlaintextSizeBytes = p.PlaintextSizeBytes,
            CiphertextSizeBytes = p.CiphertextSizeBytes,
            MimeType = p.HasMimeType ? p.MimeType : string.Empty,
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
