using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized Signal Groups V2 (zkgroup) <c>AuthCredentialWithPniResponse</c> as transmitted
/// over the wire from Relay to client during credential issuance.
/// </summary>
[ByteArray(minLength: 1, maxLength: 2000)]
public sealed partial record AuthCredentialResponseBytes;
