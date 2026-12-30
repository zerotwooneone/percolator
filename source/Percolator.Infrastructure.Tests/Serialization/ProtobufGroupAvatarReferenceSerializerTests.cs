using FluentAssertions;
using Percolator.Domain.Common;
using Percolator.Infrastructure.Serialization;
using Percolator.PluginSdk;

namespace Percolator.Infrastructure.Tests.Serialization;

[TestFixture]
public sealed class ProtobufGroupAvatarReferenceSerializerTests
{
    private ProtobufGroupAvatarReferenceSerializer _sut = null!;

    [SetUp]
    public void SetUp() => _sut = new ProtobufGroupAvatarReferenceSerializer();

    private static BlobReference CreateReference() => new()
    {
        Id = new BlobId("0123456789abcdef0123456789abcdef"),
        CiphertextSha256 = Enumerable.Repeat((byte)0x51, 32).ToArray(),
        EncryptionKey = Enumerable.Repeat((byte)0x52, 32).ToArray(),
        BaseNonce = Enumerable.Repeat((byte)0x53, 12).ToArray(),
        PlaintextSizeBytes = 4096,
        CiphertextSizeBytes = 4200,
        MimeType = "image/png",
        ExpiresAtUtc = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero),
        StorageMode = BlobStorageMode.RelayHosted,
        RelayEndpointUri = "percolator://relay.test:5001",
        Width = 128,
        Height = 128
    };

    [Test]
    public void RoundTrip_PreservesEveryField()
    {
        var reference = CreateReference();

        var serialized = _sut.Serialize(reference);
        serialized.IsSuccess.Should().BeTrue();

        var deserialized = _sut.Deserialize(serialized.Value!);
        deserialized.IsSuccess.Should().BeTrue(deserialized.Error.Description);
        var decoded = deserialized.Value!;

        decoded.Id.Should().Be(reference.Id);
        decoded.CiphertextSha256.Should().Equal(reference.CiphertextSha256);
        decoded.EncryptionKey.Should().Equal(reference.EncryptionKey);
        decoded.BaseNonce.Should().Equal(reference.BaseNonce);
        decoded.PlaintextSizeBytes.Should().Be(reference.PlaintextSizeBytes);
        decoded.CiphertextSizeBytes.Should().Be(reference.CiphertextSizeBytes);
        decoded.MimeType.Should().Be(reference.MimeType);
        decoded.ExpiresAtUtc.Should().Be(reference.ExpiresAtUtc);
        decoded.StorageMode.Should().Be(reference.StorageMode);
        decoded.RelayEndpointUri.Should().Be(reference.RelayEndpointUri);
        decoded.Width.Should().Be(reference.Width);
        decoded.Height.Should().Be(reference.Height);
    }

    [Test]
    public void RoundTrip_AbsentOptionalFields_DecodesToNull()
    {
        var reference = CreateReference() with
        {
            RelayEndpointUri = null,
            Width = null,
            Height = null,
            BlurHash = null,
            InlineThumbnail = null
        };

        var decoded = _sut.Deserialize(_sut.Serialize(reference).Value!).Value!;

        decoded.RelayEndpointUri.Should().BeNull();
        decoded.Width.Should().BeNull();
        decoded.Height.Should().BeNull();
        decoded.BlurHash.Should().BeNull();
        decoded.InlineThumbnail.Should().BeNull();
    }

    [Test]
    public void Deserialize_EmptyOrGarbage_FailsWithoutThrowing()
    {
        _sut.Deserialize(ReadOnlyMemory<byte>.Empty).IsFailure.Should().BeTrue();
        _sut.Deserialize(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }).IsFailure.Should().BeTrue();
    }
}
