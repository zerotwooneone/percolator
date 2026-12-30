using System.Buffers.Binary;
using System.Text;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

/// <summary>
/// Minimal well-formed image fixtures for avatar-flow tests. The sanitizer does not
/// validate CRCs, so chunks carry zeroed CRC bytes.
/// </summary>
public static class TestImages
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static void WriteChunk(List<byte> bytes, string type, byte[] data)
    {
        var len = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        bytes.AddRange(len);
        bytes.AddRange(Encoding.ASCII.GetBytes(type));
        bytes.AddRange(data);
        bytes.AddRange(new byte[4]);
    }

    /// <summary>A structurally valid 8×8 RGBA PNG with no ancillary chunks.</summary>
    public static byte[] MinimalPng(int width = 8, int height = 8)
    {
        var bytes = new List<byte>(PngSignature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        WriteChunk(bytes, "IHDR", ihdr);
        WriteChunk(bytes, "IDAT", [0x78, 0x9C, 0x01, 0x02, 0x03]);
        WriteChunk(bytes, "IEND", []);
        return bytes.ToArray();
    }

    /// <summary>A valid PNG carrying a tEXt metadata chunk the sanitizer must strip.</summary>
    public static byte[] PngWithMetadata()
    {
        var bytes = new List<byte>(PngSignature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, 8u);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), 8u);
        ihdr[8] = 8;
        ihdr[9] = 6;
        WriteChunk(bytes, "IHDR", ihdr);
        WriteChunk(bytes, "tEXt", Encoding.ASCII.GetBytes("Software\0tracking-metadata"));
        WriteChunk(bytes, "IDAT", [0x78, 0x9C, 0x01, 0x02, 0x03]);
        WriteChunk(bytes, "IEND", []);
        return bytes.ToArray();
    }
}
