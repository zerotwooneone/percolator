using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Percolator.Domain.Common;
using Percolator.SourceGenerators;

namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// 32-byte bearer credential issued by the relay authorizing blob/profile uploads within a
/// bounded tenancy. Sensitive secret: zeroized on disposal, constant-time equality.
/// </summary>
[ByteArray(length: 32)]
public sealed partial record UploadFormToken : ISensitiveSecret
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
