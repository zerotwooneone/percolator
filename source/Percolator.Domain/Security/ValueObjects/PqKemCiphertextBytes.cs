using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// ML-KEM-1024 (Kyber-1024) KEM ciphertext produced by encapsulation: 1,569 bytes total
/// (<c>0x08</c> prefix + 1,568-byte ciphertext). Transmitted in the handshake header so the
/// responder can decapsulate the shared secret. Not secret material.
/// </summary>
[ByteArray(length: 1569)]
public sealed partial record PqKemCiphertextBytes;
