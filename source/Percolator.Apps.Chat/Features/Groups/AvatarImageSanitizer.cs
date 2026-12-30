using System.Buffers.Binary;
using Percolator.Domain.Common;

namespace Percolator.Apps.Chat.Features.Groups;

/// <summary>
/// Bounds governing group avatar image uploads (Signal GV2 group profile parity).
/// </summary>
public static class GroupAvatarImageRules
{
    /// <summary>Maximum sanitized image payload accepted for a group avatar.</summary>
    public const long MaxAvatarImageBytes = 5L * 1024 * 1024; // 5 MiB

    /// <summary>Blob TTL applied to uploaded group avatars.</summary>
    public static readonly TimeSpan AvatarTimeToLive = TimeSpan.FromDays(30);

    public const string PngMimeType = "image/png";
    public const string JpegMimeType = "image/jpeg";
}

/// <summary>Result of <see cref="AvatarImageSanitizer.Sanitize"/> — a metadata-free image.</summary>
public sealed record SanitizedAvatarImage(byte[] Data, string MimeType, int Width, int Height);

/// <summary>
/// Dedicated metadata stripper for group avatars. PNG/JPEG only — the format is
/// content-sniffed (the declared MIME type is advisory), every metadata-bearing
/// container segment (EXIF, tEXt/zTXt/iTXt, JFIF APPn extensions, comments) is
/// dropped, and the image dimensions are re-derived from the pixel headers so a
/// caller cannot lie about size. The output is a structurally valid image built
/// from allowlisted segments only.
/// </summary>
public static class AvatarImageSanitizer
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static async Task<DomainResult<SanitizedAvatarImage>> SanitizeAsync(
        Stream source,
        long maxBytes = GroupAvatarImageRules.MaxAvatarImageBytes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                return DomainResult<SanitizedAvatarImage>.Failure(new DomainError(
                    "AVATAR_TOO_LARGE",
                    $"Avatar image exceeds the {maxBytes}-byte limit."));
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        return Sanitize(buffer.ToArray());
    }

    /// <summary>
    /// Byte-level sanitize: sniffs PNG vs JPEG, drops all non-allowlisted segments,
    /// and returns the rewritten image plus header-derived dimensions.
    /// </summary>
    public static DomainResult<SanitizedAvatarImage> Sanitize(ReadOnlyMemory<byte> image)
    {
        if (image.Length >= 8 && image.Span[..8].SequenceEqual(PngSignature))
        {
            return SanitizePng(image);
        }

        if (image.Length >= 4 && image.Span[0] == 0xFF && image.Span[1] == 0xD8)
        {
            return SanitizeJpeg(image);
        }

        return DomainResult<SanitizedAvatarImage>.Failure(new DomainError(
            "UNSUPPORTED_AVATAR_TYPE",
            "Group avatars support PNG and JPEG images only."));
    }

    // ---- PNG ---------------------------------------------------------------
    // Chunk layout: length(4 BE) | type(4 ASCII) | data | crc32(4).
    // Allowlist keeps the required critical chunks plus tRNS (transparency) and
    // the colorimetry chunks that affect faithful rendering; every metadata or
    // ancillary payload (tEXt/zTXt/iTXt/eXIf/tIME/iCCP/pHYs/bKGD/…) is dropped.
    private static readonly HashSet<uint> PngAllowedChunks = new()
    {
        ChunkType("IHDR"), ChunkType("PLTE"), ChunkType("IDAT"), ChunkType("IEND"),
        ChunkType("tRNS"), ChunkType("gAMA"), ChunkType("cHRM"), ChunkType("sRGB")
    };

    private static uint ChunkType(string fourCc) =>
        BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(fourCc));

    private static DomainResult<SanitizedAvatarImage> SanitizePng(ReadOnlyMemory<byte> image)
    {
        var output = new MemoryStream(image.Length);
        output.Write(PngSignature, 0, PngSignature.Length);

        var span = image.Span;
        var offset = 8;
        var sawIhdr = false;
        var sawIdat = false;
        var sawIend = false;
        var width = 0;
        var height = 0;

        while (!sawIend)
        {
            if (offset + 8 > span.Length)
            {
                return PngFailure("Truncated PNG: chunk header extends past the end of the image.");
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(offset, 4));
            var type = BinaryPrimitives.ReadUInt32BigEndian(span.Slice(offset + 4, 4));
            var chunkEnd = offset + 12 + length;
            if (chunkEnd > span.Length)
            {
                return PngFailure("Truncated PNG: chunk data extends past the end of the image.");
            }

            if (!sawIhdr && type != ChunkType("IHDR"))
            {
                return PngFailure("Malformed PNG: the first chunk must be IHDR.");
            }

            if (!PngAllowedChunks.Contains(type))
            {
                offset = (int)chunkEnd;
                continue;
            }

            if (type == ChunkType("IHDR"))
            {
                if (length != 13)
                {
                    return PngFailure("Malformed PNG: IHDR must be 13 bytes.");
                }

                width = (int)BinaryPrimitives.ReadUInt32BigEndian(span.Slice(offset + 8, 4));
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(span.Slice(offset + 12, 4));
                if (width <= 0 || height <= 0)
                {
                    return PngFailure("Malformed PNG: IHDR dimensions must be positive.");
                }

                sawIhdr = true;
            }
            else if (type == ChunkType("IDAT"))
            {
                sawIdat = true;
            }
            else if (type == ChunkType("IEND"))
            {
                if (length != 0)
                {
                    return PngFailure("Malformed PNG: IEND must be empty.");
                }

                sawIend = true;
            }

            output.Write(span.Slice(offset, (int)(12 + length)));
            offset = (int)chunkEnd;
        }

        if (!sawIdat)
        {
            return PngFailure("Malformed PNG: no IDAT image data present.");
        }

        return DomainResult<SanitizedAvatarImage>.Success(
            new SanitizedAvatarImage(output.ToArray(), GroupAvatarImageRules.PngMimeType, width, height));

        static DomainResult<SanitizedAvatarImage> PngFailure(string detail) =>
            DomainResult<SanitizedAvatarImage>.Failure(new DomainError("MALFORMED_AVATAR_IMAGE", detail));
    }

    // ---- JPEG --------------------------------------------------------------
    // Marker layout: 0xFF <marker> [len(2 BE) + payload] ; SOS introduces
    // entropy-coded data where 0xFF00 is a stuffed literal and 0xFFD0..D7 are
    // restart markers — copied verbatim until the next real marker.
    private static DomainResult<SanitizedAvatarImage> SanitizeJpeg(ReadOnlyMemory<byte> image)
    {
        var span = image.Span;
        var output = new MemoryStream(image.Length);
        output.WriteByte(0xFF);
        output.WriteByte(0xD8); // SOI

        var offset = 2;
        var width = 0;
        var height = 0;
        var sawSof = false;
        var sawSos = false;

        while (true)
        {
            if (offset + 2 > span.Length)
            {
                return JpegFailure("Truncated JPEG: no EOI marker found.");
            }

            if (span[offset] != 0xFF || span[offset + 1] == 0x00)
            {
                return JpegFailure("Malformed JPEG: expected a marker.");
            }

            var marker = span[offset + 1];
            offset += 2;

            if (marker == 0xD9) // EOI
            {
                if (!sawSof || !sawSos)
                {
                    return JpegFailure("Malformed JPEG: missing SOF or SOS segments.");
                }

                output.WriteByte(0xFF);
                output.WriteByte(0xD9);
                break;
            }

            if (marker == 0xD8) // stray SOI inside the stream
            {
                return JpegFailure("Malformed JPEG: unexpected SOI marker.");
            }

            if (marker >= 0xD0 && marker <= 0xD7 || marker == 0x01)
            {
                // Standalone markers (RSTn, TEM) carry no length field.
                output.WriteByte(0xFF);
                output.WriteByte(marker);
                continue;
            }

            if (offset + 2 > span.Length)
            {
                return JpegFailure("Truncated JPEG: segment length extends past the end of the image.");
            }

            var segLen = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(offset, 2));
            if (segLen < 2 || segLen > span.Length - offset)
            {
                return JpegFailure("Truncated JPEG: segment data extends past the end of the image.");
            }

            var keep = marker switch
            {
                // SOF0/1/2, DHT, DRI, SOS
                0xC0 or 0xC1 or 0xC2 or 0xC4 or 0xDD or 0xDA => true,
                // APP0 only when it is the JFIF/JFXX header (EXIF lives in APP1+).
                0xE0 => segLen >= 6 &&
                        (span.Slice(offset + 2, 4).SequenceEqual("JFIF"u8) ||
                         span.Slice(offset + 2, 4).SequenceEqual("JFXX"u8)),
                _ => false
            };

            if (keep)
            {
                output.WriteByte(0xFF);
                output.WriteByte(marker);
                output.Write(span.Slice(offset, segLen));

                if (marker is 0xC0 or 0xC1 or 0xC2 && !sawSof)
                {
                    // SOF payload: precision(1) | height(2) | width(2)
                    height = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(offset + 3, 2));
                    width = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(offset + 5, 2));
                    if (width <= 0 || height <= 0)
                    {
                        return JpegFailure("Malformed JPEG: SOF dimensions must be positive.");
                    }

                    sawSof = true;
                }
            }

            offset += segLen;

            if (marker == 0xDA)
            {
                sawSos = true;

                // Copy entropy-coded data verbatim until the next real marker.
                while (offset < span.Length)
                {
                    var b = span[offset];
                    if (b == 0xFF && offset + 1 < span.Length)
                    {
                        var next = span[offset + 1];
                        if (next == 0x00)
                        {
                            output.Write(span.Slice(offset, 2));
                            offset += 2;
                            continue;
                        }

                        if (next >= 0xD0 && next <= 0xD7)
                        {
                            output.Write(span.Slice(offset, 2));
                            offset += 2;
                            continue;
                        }

                        break; // real marker — outer loop consumes it
                    }

                    output.WriteByte(b);
                    offset++;
                }
            }
        }

        return DomainResult<SanitizedAvatarImage>.Success(
            new SanitizedAvatarImage(output.ToArray(), GroupAvatarImageRules.JpegMimeType, width, height));

        static DomainResult<SanitizedAvatarImage> JpegFailure(string detail) =>
            DomainResult<SanitizedAvatarImage>.Failure(new DomainError("MALFORMED_AVATAR_IMAGE", detail));
    }
}
