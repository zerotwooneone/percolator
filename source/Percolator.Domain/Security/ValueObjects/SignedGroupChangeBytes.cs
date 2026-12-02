using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Opaque server-signed <c>GroupChange</c> bytes (change actions plus the relay's signature)
/// as returned by the relay after a committed roster mutation.
/// </summary>
[ByteArray(minLength: 1, maxLength: 16384)]
public sealed partial record SignedGroupChangeBytes;
