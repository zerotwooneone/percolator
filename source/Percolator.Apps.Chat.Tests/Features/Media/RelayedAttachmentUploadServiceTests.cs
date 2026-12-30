using System.Buffers.Binary;
using System.Text;
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Tests.TestDoubles;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.PluginSdk;

namespace Percolator.Apps.Chat.Tests.Features.Media;

[TestFixture]
public class RelayedAttachmentUploadServiceTests
{
    private RecordingBlobStorageService _storage = null!;
    private RelayedAttachmentUploadService _sut = null!;
    private static readonly ChannelId TestChannel = ChannelId.New();

    [SetUp]
    public void SetUp()
    {
        _storage = new RecordingBlobStorageService();
        _sut = new RelayedAttachmentUploadService(
            new ChatMediaService(_storage),
            new MediaMetadataSanitizer());
    }

    [Test]
    public async Task UploadAsync_ProducesAttachableDto()
    {
        var bytes = Encoding.ASCII.GetBytes("%PDF-1.7 fake report body");
        var result = await _sut.UploadAsync(
            new RelayedAttachmentSource(new MemoryStream(bytes), "application/pdf", "annual_report.pdf"),
            TestChannel);

        result.IsSuccess.Should().BeTrue();
        var dto = result.Value;
        dto.ContentType.Should().Be("application/pdf");
        dto.FileName.Should().Be("annual_report.pdf");
        dto.ByteSize.Should().Be(bytes.Length);
        dto.BlobId.HexDigest.Should().NotBeNullOrWhiteSpace();
        dto.OutOfBandReference.Should().NotBeNull();
        dto.OutOfBandReference!.CiphertextSha256.Should().NotBeEmpty();
        dto.OutOfBandReference.MimeType.Should().Be("application/pdf");
        dto.OutOfBandReference.ExpiresAtUtc.Should().BeAfter(DateTimeOffset.UtcNow);
        // Attachable straight onto SendMessageCommand.Attachments.
        IReadOnlyList<MediaAttachmentDto> attachments = new[] { dto };
        attachments.Should().HaveCount(1);
    }

    [Test]
    public async Task UploadAsync_StripsExifMetadataBeforeUpload()
    {
        var jpeg = BuildExifJpeg("GPS:37.7749,-122.4194");

        var result = await _sut.UploadAsync(
            new RelayedAttachmentSource(new MemoryStream(jpeg), "image/jpeg", "IMG_1234.jpg"),
            TestChannel);

        result.IsSuccess.Should().BeTrue();
        _storage.CapturedPayloads.Should().HaveCount(1);
        var encryptedInput = _storage.CapturedPayloads[0];
        ContainsSequence(encryptedInput, Encoding.ASCII.GetBytes("Exif")).Should().BeFalse(
            "EXIF must be stripped before the payload reaches the encrypting upload layer");
        ContainsSequence(encryptedInput, Encoding.ASCII.GetBytes("GPS:37.7749")).Should().BeFalse();
        result.Value.ByteSize.Should().Be(encryptedInput.Length, "DTO size reflects the sanitized payload");
        result.Value.FileName.Should().BeNull("image filenames are stripped client-side");
    }

    [Test]
    public async Task UploadAsync_OversizeAttachment_RejectedBeforeUpload()
    {
        var oversized = new MemoryStream(new byte[RelayedAttachmentUploadService.MaxAttachmentBytesLimit + 1]);

        var result = await _sut.UploadAsync(
            new RelayedAttachmentSource(oversized, "application/pdf", "huge.bin"),
            TestChannel);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ATTACHMENT_TOO_LARGE");
        _storage.Requests.Should().BeEmpty("oversize must be rejected before reaching blob storage");
    }

    [Test]
    public async Task UploadAsync_AppliesDefaultBlobTimeToLive()
    {
        var result = await _sut.UploadAsync(
            new RelayedAttachmentSource(new MemoryStream(new byte[] { 1, 2, 3 }), "application/octet-stream", "data.bin"),
            TestChannel);

        result.IsSuccess.Should().BeTrue();
        _storage.Requests.Should().HaveCount(1);
        _storage.Requests[0].TimeToLive.Should().Be(_sut.DefaultBlobTimeToLive);
    }

    [Test]
    public async Task UploadAsync_CustomTimeToLive_IsPassedThrough()
    {
        var ttl = TimeSpan.FromHours(6);

        await _sut.UploadAsync(
            new RelayedAttachmentSource(
                new MemoryStream(new byte[] { 1, 2, 3 }), "application/octet-stream", "data.bin", TimeToLive: ttl),
            TestChannel);

        _storage.Requests[0].TimeToLive.Should().Be(ttl);
    }

    [Test]
    public async Task UploadManyAsync_SingleFailureDoesNotAbortBatch()
    {
        _storage.FailOnCallIndex = 1;
        var sources = new[]
        {
            new RelayedAttachmentSource(new MemoryStream(new byte[] { 1 }), "application/octet-stream", "a.bin"),
            new RelayedAttachmentSource(new MemoryStream(new byte[] { 2 }), "application/octet-stream", "b.bin"),
            new RelayedAttachmentSource(new MemoryStream(new byte[] { 3 }), "application/octet-stream", "c.bin"),
        };

        var batch = await _sut.UploadManyAsync(sources, TestChannel);

        batch.Outcomes.Should().HaveCount(3);
        batch.Outcomes[0].Result.IsSuccess.Should().BeTrue();
        batch.Outcomes[1].Result.IsFailure.Should().BeTrue();
        batch.Outcomes[1].Result.Error.Code.Should().Be("RELAY_UPLOAD_REJECTED");
        batch.Outcomes[1].FileName.Should().Be("b.bin");
        batch.Outcomes[2].Result.IsSuccess.Should().BeTrue();

        batch.AllSucceeded.Should().BeFalse();
        batch.Attachments.Should().HaveCount(2, "the send must proceed with successful attachments");
        batch.Failures.Should().HaveCount(1);
        _storage.Requests.Should().HaveCount(3, "later items still attempted after a failure");
    }

    [Test]
    public async Task UploadManyAsync_AllSucceeded_AttachmentsInOrder()
    {
        var sources = new[]
        {
            new RelayedAttachmentSource(new MemoryStream(new byte[] { 1 }), "application/octet-stream", "a.bin"),
            new RelayedAttachmentSource(new MemoryStream(new byte[] { 2 }), "application/octet-stream", "b.bin"),
        };

        var batch = await _sut.UploadManyAsync(sources, TestChannel);

        batch.AllSucceeded.Should().BeTrue();
        batch.Attachments.Should().HaveCount(2);
        batch.Attachments.Select(a => a.FileName).Should().ContainInOrder("a.bin", "b.bin");
    }

    [Test]
    public async Task DownloadAsync_RoundTripsThroughBlobStorage()
    {
        var upload = await _sut.UploadAsync(
            new RelayedAttachmentSource(new MemoryStream(new byte[] { 9, 8, 7 }), "application/octet-stream", "x.bin"),
            TestChannel);
        upload.IsSuccess.Should().BeTrue();

        var payload = new byte[] { 4, 5, 6 };
        _storage.NextDownloadResult = DomainResult<BlobDownloadResult>.Success(
            new BlobDownloadResult(new MemoryStream(payload), "application/octet-stream", payload.Length));

        var download = await _sut.DownloadAsync(upload.Value);

        download.IsSuccess.Should().BeTrue();
        var buffer = new MemoryStream();
        await download.Value.ContentStream.CopyToAsync(buffer);
        buffer.ToArray().Should().BeEquivalentTo(payload, o => o.WithStrictOrdering());
    }

    [Test]
    public async Task DownloadAsync_InlineAttachment_Rejected()
    {
        var inline = new MediaAttachmentDto(
            new BlobId("abc"), "x.bin", "application/octet-stream", 3,
            null, null, null, new byte[] { 1, 2, 3 });

        var result = await _sut.DownloadAsync(inline);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MISSING_BLOB_REFERENCE");
    }

    // ---- fixtures ----

    private static byte[] BuildExifJpeg(string exifPayload)
    {
        var ms = new MemoryStream();
        ms.Write(new byte[] { 0xFF, 0xD8 }); // SOI

        var exif = Encoding.ASCII.GetBytes("Exif\0\0" + exifPayload);
        ms.Write(new byte[] { 0xFF, 0xE1 }); // APP1
        Span<byte> len = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(len, (ushort)(exif.Length + 2));
        ms.Write(len);
        ms.Write(exif);

        ms.Write(new byte[] { 0xFF, 0xDB, 0x00, 0x04, 0x00, 0x00 }); // DQT
        ms.Write(new byte[] { 0xFF, 0xDA, 0x00, 0x02 }); // SOS
        ms.Write(new byte[] { 0xAB, 0xCD }); // scan data
        ms.Write(new byte[] { 0xFF, 0xD9 }); // EOI
        return ms.ToArray();
    }

    private static bool ContainsSequence(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length)
        {
            return false;
        }
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle))
            {
                return true;
            }
        }
        return false;
    }
}
