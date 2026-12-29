using System;
using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;

namespace Percolator.Relay.Adapters.Secrets;

/// <summary>
/// The single raw-or-base64 public-key decode convention for this assembly —
/// used by <c>ServeComposition</c> identity derivation, the <c>identity</c>
/// verb, and the <c>admin</c> public-key fallback so all three accept the
/// exact same file format: raw 32-byte Ed25519 key, or UTF-8 base64 decoding
/// to 32 bytes. Mirrors the raw-then-base64 convention
/// <c>RelaySecretsOptions</c> applies in Infrastructure.
/// </summary>
internal static class RelayPublicKeyCodec
{
    /// <summary>Ed25519 public-key length — the single key-length constant for this assembly.</summary>
    internal const int KeyLength = 32;

    /// <summary>
    /// Returns the 32-byte public key, or <c>null</c> when the file content is
    /// neither a raw key nor UTF-8 base64 decoding to one. The intermediate
    /// decode buffer is zeroized; callers zeroize the returned key when done.
    /// </summary>
    public static byte[]? DecodeRawOrBase64Utf8(ReadOnlySpan<byte> fileBytes)
    {
        if (fileBytes.Length == KeyLength)
        {
            return fileBytes.ToArray();
        }

        // Files written by `echo <b64> > key` carry a trailing newline that
        // DecodeFromUtf8 (unlike Convert.FromBase64String) does not tolerate.
        fileBytes = fileBytes.TrimEnd("\r\n \t"u8);

        var buffer = new byte[fileBytes.Length];
        var status = Base64.DecodeFromUtf8(fileBytes, buffer, out var consumed, out var written);
        if (status != OperationStatus.Done || consumed != fileBytes.Length || written != KeyLength)
        {
            CryptographicOperations.ZeroMemory(buffer);
            return null;
        }

        var result = buffer[..written];
        CryptographicOperations.ZeroMemory(buffer);
        return result;
    }
}
