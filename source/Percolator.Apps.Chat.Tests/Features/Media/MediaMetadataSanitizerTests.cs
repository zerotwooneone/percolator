using System.Buffers.Binary;
using System.Text;
using Percolator.Apps.Chat.Features.Media;

namespace Percolator.Apps.Chat.Tests.Features.Media;

[TestFixture]
public class MediaMetadataSanitizerTests
{
    private MediaMetadataSanitizer _sut = null!;

    [SetUp]
    public void SetUp() => _sut = new MediaMetadataSanitizer();

    [TestCase("image/jpeg", true)]
    [TestCase("image/jpg", true)]
    [TestCase("image/png", true)]
    [TestCase("image/webp", true)]
    [TestCase("image/gif", false)]
    [TestCase("video/mp4", false)]
    [TestCase("application/pdf", false)]
    [TestCase(null, false)]
    public void RequiresSanitization_OnlyKnownImageContainers(string? contentType, bool expected)
    {
        _sut.RequiresSanitization(contentType).Should().Be(expected);
    }

    [Test]
    public void Sanitize_Jpeg_StripsExifIptcXmpAndCommentSegments()
    {
        var jpeg = BuildJpeg(
            Segment(0xE0, Encoding.ASCII.GetBytes("JFIF\0" + new string('\0', 11))),
            Segment(0xE1, Encoding.ASCII.GetBytes("Exif\0\0" + "GPS:37.7749,-122.4194")),
            Segment(0xE1, Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0<x:xmpmeta/>")),
            Segment(0xED, Encoding.ASCII.GetBytes("Photoshop 3.0\0IPTC-data")),
            Segment(0xFE, Encoding.ASCII.GetBytes("taken at home on my iPhone")),
            Segment(0xDB, new byte[] { 0x01, 0x02, 0x03 }));

        var result = _sut.Sanitize(jpeg, "image/jpeg");

        result.Should().StartWith(new byte[] { 0xFF, 0xD8 });
        ContainsSequence(result, new byte[] { 0xFF, 0xE1 }).Should().BeFalse("APP1 EXIF/XMP must be dropped");
        ContainsSequence(result, new byte[] { 0xFF, 0xED }).Should().BeFalse("APP13 IPTC must be dropped");
        ContainsSequence(result, new byte[] { 0xFF, 0xFE }).Should().BeFalse("COM must be dropped");
        ContainsSequence(result, Encoding.ASCII.GetBytes("GPS:37.7749")).Should().BeFalse();
        ContainsSequence(result, Encoding.ASCII.GetBytes("taken at home")).Should().BeFalse();
        // Required structural segments survive.
        ContainsSequence(result, new byte[] { 0xFF, 0xE0 }).Should().BeTrue("JFIF APP0 must survive");
        ContainsSequence(result, new byte[] { 0xFF, 0xDB }).Should().BeTrue("DQT must survive");
        ContainsSequence(result, new byte[] { 0xFF, 0xDA }).Should().BeTrue("SOS must survive");
        ContainsSequence(result, new byte[] { 0xFF, 0xD9 }).Should().BeTrue("EOI must survive");
        ContainsSequence(result, Encoding.ASCII.GetBytes("JFIF")).Should().BeTrue();
    }

    [Test]
    public void Sanitize_Jpeg_MalformedInput_ReturnedUnchanged()
    {
        var notJpeg = new byte[] { 0x00, 0x01, 0x02, 0x03, 0xFF };
        var result = _sut.Sanitize(notJpeg, "image/jpeg");
        result.Should().BeEquivalentTo(notJpeg, o => o.WithStrictOrdering());
    }

    [Test]
    public void Sanitize_Png_StripsExifAndTextChunks()
    {
        var png = BuildPng(
            Chunk("IHDR", new byte[13]),
            Chunk("eXIf", Encoding.ASCII.GetBytes("MM\0*GPS")),
            Chunk("tEXt", Encoding.ASCII.GetBytes("Location\0mountain cabin")),
            Chunk("IDAT", new byte[] { 0x78, 0x9C }),
            Chunk("IEND", Array.Empty<byte>()));

        var result = _sut.Sanitize(png, "image/png");

        ContainsSequence(result, Encoding.ASCII.GetBytes("eXIf")).Should().BeFalse();
        ContainsSequence(result, Encoding.ASCII.GetBytes("tEXt")).Should().BeFalse();
        ContainsSequence(result, Encoding.ASCII.GetBytes("mountain cabin")).Should().BeFalse();
        ContainsSequence(result, Encoding.ASCII.GetBytes("IHDR")).Should().BeTrue();
        ContainsSequence(result, Encoding.ASCII.GetBytes("IDAT")).Should().BeTrue();
        ContainsSequence(result, Encoding.ASCII.GetBytes("IEND")).Should().BeTrue();
    }

    [Test]
    public void Sanitize_WebP_StripsExifXmpChunksAndClearsVp8xFlags()
    {
        var webp = BuildWebP(
            vp8xFlags: (byte)(0x20 | 0x08 | 0x04 | 0x10), // ICC + EXIF + XMP + Alpha
            ("EXIF", Encoding.ASCII.GetBytes("II*\0GPS")),
            ("XMP ", Encoding.ASCII.GetBytes("<x:xmpmeta/>")));

        var result = _sut.Sanitize(webp, "image/webp");

        ContainsSequence(result, Encoding.ASCII.GetBytes("EXIF")).Should().BeFalse();
        ContainsSequence(result, Encoding.ASCII.GetBytes("XMP ")).Should().BeFalse();
        ContainsSequence(result, Encoding.ASCII.GetBytes("GPS")).Should().BeFalse();

        // VP8X metadata capability bits cleared; Alpha bit preserved.
        var vp8xOffset = FindSequence(result, Encoding.ASCII.GetBytes("VP8X"));
        vp8xOffset.Should().BeGreaterThan(0);
        var flags = result[vp8xOffset + 4 + 4]; // fourcc + length → flags byte
        (flags & 0x20).Should().Be(0, "ICC flag must be cleared");
        (flags & 0x08).Should().Be(0, "EXIF flag must be cleared");
        (flags & 0x04).Should().Be(0, "XMP flag must be cleared");
        (flags & 0x10).Should().Be(0x10, "Alpha flag must be preserved");

        // RIFF container size is consistent with the stripped body.
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(4, 4));
        riffSize.Should().Be((uint)(result.Length - 8));
    }

    [Test]
    public void Sanitize_NonImagePayload_PassesThroughUnchanged()
    {
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.7 Exif metadata-looking bytes stay");
        var result = _sut.Sanitize(pdf, "application/pdf");
        result.Should().BeEquivalentTo(pdf, o => o.WithStrictOrdering());
    }

    [Test]
    public async Task SanitizeAsync_ImageStream_ProducesScrubbedStream()
    {
        var jpeg = BuildJpeg(
            Segment(0xE1, Encoding.ASCII.GetBytes("Exif\0\0GPS")),
            Segment(0xDB, new byte[] { 0x0F }));

        using var sanitized = await _sut.SanitizeAsync(new MemoryStream(jpeg), "image/jpeg");

        sanitized.CanSeek.Should().BeTrue();
        ContainsSequence(sanitized.ToArray(), Encoding.ASCII.GetBytes("Exif")).Should().BeFalse();
    }

    // ---- fixtures ----

    private static byte[] Segment(byte marker, byte[] payload)
    {
        var length = (ushort)(payload.Length + 2);
        var bytes = new byte[2 + length];
        bytes[0] = 0xFF;
        bytes[1] = marker;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), length);
        payload.CopyTo(bytes.AsSpan(4));
        return bytes;
    }

    private static byte[] BuildJpeg(params byte[][] segments)
    {
        var ms = new MemoryStream();
        ms.Write(new byte[] { 0xFF, 0xD8 });
        foreach (var seg in segments)
        {
            ms.Write(seg);
        }
        ms.Write(new byte[] { 0xFF, 0xDA }); // SOS marker
        ms.Write(new byte[] { 0x00, 0x0C }); // SOS segment length
        ms.Write(new byte[] { 0x03, 0x01, 0x00, 0x02, 0x11, 0x03, 0x11, 0x00, 0x3F, 0x00 });
        ms.Write(new byte[] { 0xAB, 0xCD, 0xEF }); // scan data
        ms.Write(new byte[] { 0xFF, 0xD9 }); // EOI
        return ms.ToArray();
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        var ms = new MemoryStream();
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        ms.Write(len);
        ms.Write(Encoding.ASCII.GetBytes(type));
        ms.Write(data);
        ms.Write(new byte[4]); // CRC (irrelevant for sanitizer tests)
        return ms.ToArray();
    }

    private static byte[] BuildPng(params byte[][] chunks)
    {
        var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        foreach (var chunk in chunks)
        {
            ms.Write(chunk);
        }
        return ms.ToArray();
    }

    private static byte[] BuildWebP(byte vp8xFlags, params (string FourCc, byte[] Payload)[] chunks)
    {
        var body = new MemoryStream();
        // VP8X extended header chunk (10-byte payload).
        var vp8xPayload = new byte[10];
        vp8xPayload[0] = vp8xFlags;
        WriteRiffChunk(body, "VP8X", vp8xPayload);
        WriteRiffChunk(body, "VP8 ", new byte[] { 0x2F, 0x9B, 0x01, 0x2A });
        foreach (var (fourCc, payload) in chunks)
        {
            WriteRiffChunk(body, fourCc, payload);
        }

        var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("RIFF"));
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(4 + body.Length));
        ms.Write(size);
        ms.Write(Encoding.ASCII.GetBytes("WEBP"));
        ms.Write(body.ToArray());
        return ms.ToArray();
    }

    private static void WriteRiffChunk(Stream stream, string fourCc, byte[] payload)
    {
        stream.Write(Encoding.ASCII.GetBytes(fourCc));
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(len, (uint)payload.Length);
        stream.Write(len);
        stream.Write(payload);
        if ((payload.Length & 1) == 1)
        {
            stream.WriteByte(0);
        }
    }

    private static bool ContainsSequence(byte[] haystack, byte[] needle) =>
        FindSequence(haystack, needle) >= 0;

    private static int FindSequence(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length)
        {
            return -1;
        }
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle))
            {
                return i;
            }
        }
        return -1;
    }
}
