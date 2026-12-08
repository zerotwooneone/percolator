using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.SourceGenerators;

namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// 32-byte random per-device bearer credential authorizing mailbox draining (and re-registration)
/// on a relay. Signal's account-auth-password analogue: a random secret distinct from the
/// ProfileKey-derived <see cref="DeliveryToken"/> (UAK), which must never authorize draining.
/// </summary>
[ByteArray(length: 32)]
public sealed partial record DrainToken : ISensitiveSecret
{
    /// <summary>
    /// Generates a fresh 32-byte cryptographically secure random drain token.
    /// </summary>
    public static DrainToken GenerateRandom()
    {
        var bytes = new byte[32];
        RandomNumberGenerator.Fill(bytes);
        return FromBytesOwned(bytes);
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
