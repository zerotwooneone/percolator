using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized Signal Groups V2 (zkgroup) <c>AuthCredentialWithPni</c>, received and verified
/// client-side via <c>ReceiveAuthCredentialWithPni</c> and persisted in the client's encrypted
/// database for presentation generation.
/// </summary>
[ByteArray(minLength: 1, maxLength: 1000)]
public sealed partial record AuthCredentialBytes;
