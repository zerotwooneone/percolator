using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// 32-byte ML-KEM-1024 shared secret output of encapsulation/decapsulation. Mixed into the
/// PQXDH master secret KDF input and then immediately zeroized. Sensitive key material with
/// deterministic zeroization.
/// </summary>
[ByteArray(length: 32)]
public sealed partial record PqSharedSecretBytes : ISensitiveSecret
{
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
