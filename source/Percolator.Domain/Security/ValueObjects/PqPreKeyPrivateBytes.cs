using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// ML-KEM-1024 (Kyber-1024) secret key bytes as emitted by libsignal: 3,169 bytes total
/// (<c>0x08</c> prefix + 3,168-byte key). Sensitive key material with deterministic zeroization.
/// </summary>
[ByteArray(length: 3169)]
public sealed partial record PqPreKeyPrivateBytes : ISensitiveSecret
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
