namespace Percolator.Infrastructure.Tests.Serialization;

using System;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Infrastructure.Serialization;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;

[TestFixture]
public class PeerProfileMetadataStorageSerializerTests
{
    private static BlobReference CreateBlobReference() => new()
    {
        Id = new BlobId("abcd1234"),
        CiphertextSha256 = new byte[] { 0x01, 0x02 },
        EncryptionKey = new byte[] { 0x03 },
        BaseNonce = new byte[] { 0x04, 0x05, 0x06 },
        PlaintextSizeBytes = 1234,
        CiphertextSizeBytes = 1400,
        MimeType = "image/png",
        ExpiresAtUtc = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero),
        StorageMode = BlobStorageMode.RelayHosted,
        RelayEndpointUri = "percolator://relay.example.test:5001",
        BlurHash = "LEHV6nWB2yk8",
        InlineThumbnail = new byte[] { 0x09 },
        Waveform = new byte[] { 0x0A, 0x0B },
        Width = 640,
        Height = 480,
        DurationSeconds = 12
    };

    [Test]
    public void MetadataRoundTrip_PreservesAllFields()
    {
        var metadata = new ProfileMetadata(
            "Alice",
            new byte[] { 0xAA, 0xBB },
            "status bio",
            42,
            CreateBlobReference());

        var restored = PeerProfileMetadataStorageSerializer.DeserializeMetadata(
            PeerProfileMetadataStorageSerializer.SerializeMetadata(metadata));

        restored.DisplayName.Should().Be("Alice");
        restored.AvatarBytes.Should().Equal(new byte[] { 0xAA, 0xBB });
        restored.StatusBio.Should().Be("status bio");
        restored.Revision.Should().Be(42u);
        restored.AvatarReference.Should().NotBeNull();
        AssertBlobReferenceEqual(restored.AvatarReference!, CreateBlobReference());
    }

    [Test]
    public void MetadataRoundTrip_AbsentOptionals_PreservesNulls()
    {
        var metadata = new ProfileMetadata("Bob", null, null, 0, null);

        var restored = PeerProfileMetadataStorageSerializer.DeserializeMetadata(
            PeerProfileMetadataStorageSerializer.SerializeMetadata(metadata));

        restored.DisplayName.Should().Be("Bob");
        restored.AvatarBytes.Should().BeNull();
        restored.StatusBio.Should().BeNull();
        restored.Revision.Should().Be(0u);
        restored.AvatarReference.Should().BeNull();
    }

    [Test]
    public void AvatarReferenceRoundTrip_PreservesAllFields()
    {
        var restored = PeerProfileMetadataStorageSerializer.DeserializeAvatarReference(
            PeerProfileMetadataStorageSerializer.SerializeAvatarReference(CreateBlobReference()));

        AssertBlobReferenceEqual(restored, CreateBlobReference());
    }

    [Test]
    public void AvatarReferenceRoundTrip_AbsentOptionals_PreservesNulls()
    {
        var reference = new BlobReference
        {
            Id = new BlobId("deadbeef"),
            CiphertextSha256 = new byte[] { 0x01 },
            EncryptionKey = new byte[] { 0x02 },
            BaseNonce = new byte[] { 0x03 },
            PlaintextSizeBytes = 10,
            CiphertextSizeBytes = 12,
            MimeType = "application/octet-stream",
            ExpiresAtUtc = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
            StorageMode = BlobStorageMode.RelayHosted
        };

        var restored = PeerProfileMetadataStorageSerializer.DeserializeAvatarReference(
            PeerProfileMetadataStorageSerializer.SerializeAvatarReference(reference));

        restored.RelayEndpointUri.Should().BeNull();
        restored.BlurHash.Should().BeNull();
        restored.InlineThumbnail.Should().BeNull();
        restored.Waveform.Should().BeNull();
        restored.Width.Should().BeNull();
        restored.Height.Should().BeNull();
        restored.DurationSeconds.Should().BeNull();
    }

    [Test]
    public void AvatarReferenceRoundTrip_EmptyMimeType_LeavesFieldAbsent()
    {
        var reference = CreateBlobReference() with { MimeType = string.Empty };

        var restored = PeerProfileMetadataStorageSerializer.DeserializeAvatarReference(
            PeerProfileMetadataStorageSerializer.SerializeAvatarReference(reference));

        restored.MimeType.Should().BeEmpty("absent mime_type round-trips to the empty-string domain value");
    }

    [Test]
    public void DeserializeMetadata_EmptyBlob_ReturnsEmptyMetadata()
    {
        var restored = PeerProfileMetadataStorageSerializer.DeserializeMetadata(Array.Empty<byte>());

        restored.DisplayName.Should().Be(string.Empty);
        restored.AvatarBytes.Should().BeNull();
        restored.StatusBio.Should().BeNull();
        restored.Revision.Should().Be(0u);
        restored.AvatarReference.Should().BeNull();
    }

    [Test]
    public void DeserializeMetadata_CorruptBlob_Throws()
    {
        var act = () => PeerProfileMetadataStorageSerializer.DeserializeMetadata(new byte[] { 0xFF, 0xFF, 0xFF });

        act.Should().Throw<Exception>("a corrupt storage blob must fail closed, not silently collapse to empty metadata");
    }

    private static void AssertBlobReferenceEqual(BlobReference actual, BlobReference expected)
    {
        actual.Id.Should().Be(expected.Id);
        actual.CiphertextSha256.Should().Equal(expected.CiphertextSha256);
        actual.EncryptionKey.Should().Equal(expected.EncryptionKey);
        actual.BaseNonce.Should().Equal(expected.BaseNonce);
        actual.PlaintextSizeBytes.Should().Be(expected.PlaintextSizeBytes);
        actual.CiphertextSizeBytes.Should().Be(expected.CiphertextSizeBytes);
        actual.MimeType.Should().Be(expected.MimeType);
        actual.ExpiresAtUtc.ToUnixTimeSeconds().Should().Be(expected.ExpiresAtUtc.ToUnixTimeSeconds());
        actual.StorageMode.Should().Be(expected.StorageMode);
        actual.RelayEndpointUri.Should().Be(expected.RelayEndpointUri);
        actual.BlurHash.Should().Be(expected.BlurHash);
        actual.InlineThumbnail.Should().Equal(expected.InlineThumbnail ?? Array.Empty<byte>());
        actual.Waveform.Should().Equal(expected.Waveform ?? Array.Empty<byte>());
        actual.Width.Should().Be(expected.Width);
        actual.Height.Should().Be(expected.Height);
        actual.DurationSeconds.Should().Be(expected.DurationSeconds);
    }
}
