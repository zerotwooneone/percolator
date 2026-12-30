using System.Buffers.Binary;

namespace Percolator.Apps.Chat.Features.Media;

/// <summary>
/// Dependency-free, byte-level metadata scrubber for the relayed attachment upload path.
/// Strips EXIF/IPTC/XMP/GPS-bearing segments client-side BEFORE the payload is chunked and
/// encrypted (Lens 3 control for HAZ-PAYLOAD-METADATA-EXPOSURE).
/// Supports JPEG (APPn/COM segment stripping), PNG (ancillary chunk stripping), and
/// WebP (RIFF EXIF/XMP/ICCP chunk stripping + VP8X flag clearing). All other payloads pass
/// through unchanged. Unparseable input is returned unmodified rather than corrupted.
/// </summary>
public sealed class MediaMetadataSanitizer
{
    /// <summary>Returns true when the content type carries a container this sanitizer can scrub.</summary>
    public bool RequiresSanitization(string? contentType) => Normalize(contentType) != ContainerKind.None;

    /// <summary>
    /// Strips metadata-bearing segments from <paramref name="source"/> into a new stream.
    /// Unsupported or malformed payloads are copied through unchanged.
    /// </summary>
    public async ValueTask<MemoryStream> SanitizeAsync(
        Stream source,
        string? contentType,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var buffer = new MemoryStream(source.CanSeek ? (int)Math.Min(source.Length, int.MaxValue) : 0);
        await source.CopyToAsync(buffer, ct).ConfigureAwait(false);
        var sanitized = Sanitize(buffer.ToArray(), contentType);
        return new MemoryStream(sanitized, writable: false);
    }

    /// <summary>
    /// Synchronous span-based core; returns a new buffer with metadata segments removed, or a
    /// copy of the input when the container is unsupported or malformed.
    /// </summary>
    public byte[] Sanitize(ReadOnlySpan<byte> source, string? contentType)
    {
        var kind = Normalize(contentType);
        return kind switch
        {
            ContainerKind.Jpeg => StripJpeg(source),
            ContainerKind.Png => StripPng(source),
            ContainerKind.WebP => StripWebP(source),
            _ => source.ToArray(),
        };
    }

    private enum ContainerKind { None, Jpeg, Png, WebP }

    private static ContainerKind Normalize(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return ContainerKind.None;
        }

        var mime = contentType.Trim().ToLowerInvariant();
        return mime switch
        {
            "image/jpeg" or "image/jpg" or "image/pjpeg" => ContainerKind.Jpeg,
            "image/png" or "image/x-png" => ContainerKind.Png,
            "image/webp" => ContainerKind.WebP,
            _ => ContainerKind.None,
        };
    }

    // JPEG APPn markers dropped entirely (segment-level erase):
    // 0xE1 APP1  — EXIF + XMP ("http://ns.adobe.com/xap/1.0/")
    // 0xE2 APP2  — ICC_PROFILE / FlashPix device metadata
    // 0xEB APP11 — JUMBF universal metadata box
    // 0xED APP13 — Photoshop IRB (IPTC)
    // 0xFE COM   — free-text comment field
    private static readonly HashSet<byte> JpegDroppedMarkers = new() { 0xE1, 0xE2, 0xEB, 0xED, 0xFE };

    private static byte[] StripJpeg(ReadOnlySpan<byte> source)
    {
        const byte markerPrefix = 0xFF;
        const byte soi = 0xD8;
        const byte eoi = 0xD9;
        const byte sos = 0xDA;

        if (source.Length < 4 || source[0] != markerPrefix || source[1] != soi)
        {
            return source.ToArray();
        }

        var output = new MemoryStream(source.Length);
        output.Write(source[..2]); // SOI
        var position = 2;
        var markerBytes = new byte[2];

        while (position < source.Length)
        {
            // Skip padding bytes between segments.
            if (source[position] != markerPrefix)
            {
                return source.ToArray(); // malformed segment stream — pass through
            }
            while (position < source.Length && source[position] == markerPrefix)
            {
                position++;
            }
            if (position >= source.Length)
            {
                break;
            }

            byte marker = source[position++];
            markerBytes[0] = markerPrefix;
            markerBytes[1] = marker;

            // SOS or EOI: write marker + copy the remainder verbatim (compressed scan data
            // may legitimately contain 0xFF sequences and must not be parsed further).
            if (marker == sos || marker == eoi)
            {
                output.Write(markerBytes);
                output.Write(source[position..]);
                return output.ToArray();
            }

            // Standalone markers without a length field (RSTn, TEM, SOI).
            if (marker == soi || (marker >= 0xD0 && marker <= 0xD7) || marker == 0x01)
            {
                output.Write(markerBytes);
                continue;
            }

            if (position + 2 > source.Length)
            {
                return source.ToArray();
            }

            ushort segmentLength = BinaryPrimitives.ReadUInt16BigEndian(source[position..]);
            if (segmentLength < 2 || position + segmentLength > source.Length)
            {
                return source.ToArray();
            }

            if (!JpegDroppedMarkers.Contains(marker))
            {
                output.Write(markerBytes);
                output.Write(source[position..(position + segmentLength)]);
            }

            position += segmentLength;
        }

        return output.ToArray();
    }

    private static readonly HashSet<string> PngDroppedChunks = new(StringComparer.Ordinal)
    {
        "eXIf", // EXIF (incl. GPS IFD)
        "tEXt", // ISO-8859-1 free-text metadata
        "zTXt", // compressed free-text metadata
        "iTXt", // internationalized free-text metadata
        "iCCP", // embedded ICC profile metadata
    };

    private static byte[] StripPng(ReadOnlySpan<byte> source)
    {
        ReadOnlySpan<byte> signature = stackalloc byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        if (source.Length < signature.Length + 12 || !source[..8].SequenceEqual(signature))
        {
            return source.ToArray();
        }

        var output = new MemoryStream(source.Length);
        output.Write(source[..8]);
        var position = 8;

        while (position + 12 <= source.Length)
        {
            uint dataLength = BinaryPrimitives.ReadUInt32BigEndian(source[position..]);
            var type = System.Text.Encoding.ASCII.GetString(source.Slice(position + 4, 4));
            long totalLength = (long)dataLength + 12; // length + type + data + CRC

            if (position + totalLength > source.Length)
            {
                return source.ToArray(); // truncated chunk — pass through
            }

            if (!PngDroppedChunks.Contains(type))
            {
                output.Write(source[position..(int)(position + totalLength)]);
            }

            position += (int)totalLength;

            if (type == "IEND")
            {
                break;
            }
        }

        // Preserve any trailing bytes after IEND verbatim.
        if (position < source.Length)
        {
            output.Write(source[position..]);
        }

        return output.ToArray();
    }

    private static readonly HashSet<string> WebPDroppedChunks = new(StringComparer.Ordinal)
    {
        "EXIF", // EXIF metadata (incl. GPS)
        "XMP ", // XMP metadata
        "ICCP", // ICC profile metadata
    };

    private const byte Vp8xIccFlag = 0x20;
    private const byte Vp8xExifFlag = 0x08;
    private const byte Vp8xXmpFlag = 0x04;

    private static byte[] StripWebP(ReadOnlySpan<byte> source)
    {
        // RIFF container: "RIFF" <u32le size> "WEBP" <chunks: fourcc + u32le size + payload (+pad)>
        if (source.Length < 20 ||
            !source[..4].SequenceEqual("RIFF"u8) ||
            !source.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return source.ToArray();
        }

        // Defer writing the RIFF header until we know the new payload size.
        var output = new MemoryStream(source.Length);
        var position = 12;

        while (position + 8 <= source.Length)
        {
            var fourCc = System.Text.Encoding.ASCII.GetString(source.Slice(position, 4));
            uint payloadLength = BinaryPrimitives.ReadUInt32LittleEndian(source[(position + 4)..]);
            long paddedLength = (long)payloadLength + (payloadLength & 1); // chunks are 2-byte aligned
            long totalLength = 8 + paddedLength;

            if (position + totalLength > source.Length)
            {
                return source.ToArray(); // truncated chunk — pass through
            }

            if (WebPDroppedChunks.Contains(fourCc))
            {
                position += (int)totalLength;
                continue;
            }

            var chunk = source[position..(int)(position + totalLength)];

            if (fourCc == "VP8X" && payloadLength == 10)
            {
                // Clear the capability bits that advertised the metadata we just removed.
                var mutable = chunk.ToArray();
                mutable[8] = (byte)(mutable[8] & ~(Vp8xIccFlag | Vp8xExifFlag | Vp8xXmpFlag));
                output.Write(mutable);
            }
            else
            {
                output.Write(chunk);
            }

            position += (int)totalLength;
        }

        var body = output.ToArray();
        var result = new MemoryStream(body.Length + 12);
        result.Write("RIFF"u8);
        Span<byte> sizeField = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(sizeField, (uint)(4 + body.Length)); // "WEBP" + chunks
        result.Write(sizeField);
        result.Write("WEBP"u8);
        result.Write(body);
        return result.ToArray();
    }
}
