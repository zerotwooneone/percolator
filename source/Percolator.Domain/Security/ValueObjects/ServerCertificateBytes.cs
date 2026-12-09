using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized libsignal <c>ServerCertificate</c> (protobuf, variable length) authenticating
/// the relay's signing key chain inside a <see cref="SenderCertificateBytes"/>.
/// </summary>
[ByteArray(minLength: 1, maxLength: 8192)]
public sealed partial record ServerCertificateBytes;
