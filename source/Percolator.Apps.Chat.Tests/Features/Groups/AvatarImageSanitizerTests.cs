using System.Buffers.Binary;
using System.Text;
using FluentAssertions;
using Percolator.Apps.Chat.Features.Groups;

namespace Percolator.Apps.Chat.Tests.Features.Groups;

[TestFixture]
public sealed class AvatarImageSanitizerTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static void WriteChunk(List<byte> bytes, string type, byte[] data)
    {
        var len = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        bytes.AddRange(len);
        bytes.AddRange(Encoding.ASCII.GetBytes(type));
        bytes.AddRange(data);
        bytes.AddRange(new byte[4]); // CRC — the sanitizer does not validate it
    }

    private static byte[] MinimalPng(int width = 8, int height = 8, bool withTextChunk = false)
    {
        var bytes = new List<byte>(PngSignature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 6;  // RGBA
        WriteChunk(bytes, "IHDR", ihdr);
        if (withTextChunk)
        {
            WriteChunk(bytes, "tEXt", Encoding.ASCII.GetBytes("Software\0tracking-metadata"));
        }

        WriteChunk(bytes, "IDAT", [0x78, 0x9C, 0x01, 0x02, 0x03]);
        WriteChunk(bytes, "IEND", []);
        return bytes.ToArray();
    }

    private static byte[] MinimalJpeg(int width = 16, int height = 32, bool withExif = true)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 }; // SOI

        void Segment(byte marker, byte[] payload)
        {
            bytes.Add(0xFF);
            bytes.Add(marker);
            var len = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(len, (ushort)(payload.Length + 2));
            bytes.AddRange(len);
            bytes.AddRange(payload);
        }

        if (withExif)
        {
            // APP1 EXIF — must be stripped.
            Segment(0xE1, Encoding.ASCII.GetBytes("Exif\0\0metadata-payload"));
        }

        // SOF0: precision(1) | height(2) | width(2) | components + sampling
        var sof = new byte[9];
        sof[0] = 8;
        BinaryPrimitives.WriteUInt16BigEndian(sof.AsSpan(1), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(sof.AsSpan(3), (ushort)width);
        sof[5] = 3;
        Segment(0xC0, sof);

        // SOS header then entropy-coded bytes then EOI.
        Segment(0xDA, [0x03, 0x01, 0x00, 0x02]);
        bytes.AddRange([0x11, 0x22, 0x33]);
        bytes.AddRange([0xFF, 0xD9]);

        return bytes.ToArray();
    }

    [Test]
    public async Task Sanitize_Png_StripsMetadataChunks_AndReportsHeaderDimensions()
    {
        var result = await AvatarImageSanitizer.SanitizeAsync(
            new MemoryStream(MinimalPng(width: 8, height: 12, withTextChunk: true)));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        var image = result.Value!;
        image.MimeType.Should().Be(GroupAvatarImageRules.PngMimeType);
        image.Width.Should().Be(8);
        image.Height.Should().Be(12);
        Encoding.ASCII.GetString(image.Data).Should().NotContain("tEXt",
            "ancillary metadata chunks are dropped from the sanitized output");
        image.Data[..8].Should().Equal(PngSignature);
    }

    [Test]
    public async Task Sanitize_Jpeg_StripsAppSegments_AndReportsSofDimensions()
    {
        var result = await AvatarImageSanitizer.SanitizeAsync(
            new MemoryStream(MinimalJpeg(width: 16, height: 32, withExif: true)));

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        var image = result.Value!;
        image.MimeType.Should().Be(GroupAvatarImageRules.JpegMimeType);
        image.Width.Should().Be(16);
        image.Height.Should().Be(32);
        image.Data.Should().NotContain((byte)0xE1,
            "the EXIF APP1 segment marker must not survive sanitization");
    }

    [Test]
    public async Task Sanitize_NonImagePayload_ReturnsUnsupportedType()
    {
        var result = await AvatarImageSanitizer.SanitizeAsync(
            new MemoryStream(Encoding.ASCII.GetBytes("not an image at all")));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("UNSUPPORTED_AVATAR_TYPE");
    }

    [Test]
    public async Task Sanitize_TruncatedPng_ReturnsMalformed()
    {
        var png = MinimalPng();
        var truncated = png[..(png.Length - 5)]; // cut inside the IEND chunk

        var result = await AvatarImageSanitizer.SanitizeAsync(new MemoryStream(truncated));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("MALFORMED_AVATAR_IMAGE");
    }

    [Test]
    public async Task Sanitize_StreamBeyondLimit_ReturnsTooLarge()
    {
        var result = await AvatarImageSanitizer.SanitizeAsync(
            new MemoryStream(MinimalPng()), maxBytes: 10);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("AVATAR_TOO_LARGE");
    }
}
