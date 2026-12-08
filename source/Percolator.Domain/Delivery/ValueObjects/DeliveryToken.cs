using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.Domain.Security.ValueObjects;
using Percolator.SourceGenerators;

namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Signal's exact 16-byte Unidentified Access Key (UAK), derived solely from the recipient's
/// 32-byte <see cref="ProfileKey"/>. Implements Signal Sealed Sender delivery authorization:
/// holding the recipient's ProfileKey authorizes message enqueue without revealing the sender's
/// identity. Account-wide across all of the recipient's devices. Never authorizes draining —
/// draining requires the per-device <see cref="DrainToken"/>.
/// </summary>
[ByteArray(length: 16)]
public sealed partial record DeliveryToken : ISensitiveSecret
{
    /// <summary>
    /// Derives Signal's exact 16-byte Unidentified Access Key from the recipient's profile key:
    /// AES-256-GCM(key = profileKey, nonce = 0^12, plaintext = 0^16); the 16-byte ciphertext IS
    /// the UAK and the authentication tag is discarded. Matches libsignal
    /// ProfileKey::derive_access_key.
    /// </summary>
    public static DeliveryToken DeriveFromProfileKey(ProfileKey profileKey)
    {
        ArgumentNullException.ThrowIfNull(profileKey);

        Span<byte> nonce = stackalloc byte[12];
        Span<byte> plaintext = stackalloc byte[16];
        var uak = new byte[16];
        Span<byte> tag = stackalloc byte[16];

        using (var aesGcm = new AesGcm(profileKey.Span, 16))
        {
            aesGcm.Encrypt(nonce, plaintext, uak, tag);
        }

        CryptographicOperations.ZeroMemory(tag);
        return FromBytesOwned(uak);
    }

    public void Zeroize()
    {
        if (MemoryMarshal.TryGetArray(_value, out var segment) && segment.Array != null)
        {
            CryptographicOperations.ZeroMemory(segment.Array.AsSpan(segment.Offset, segment.Count));
        }
    }

    public void Dispose()
    {
        Zeroize();
    }
}
