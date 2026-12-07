using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// ML-KEM-1024 (Kyber-1024) public key bytes as emitted by libsignal: 1,569 bytes total
/// (<c>0x08</c> prefix + 1,568-byte key). Because the prefix is already inside the buffer,
/// signatures and associated data cover this exact byte sequence (<c>EncodeKEM(x) == x</c>).
/// </summary>
[ByteArray(length: 1569)]
public sealed partial record PqPreKeyPublicBytes;
