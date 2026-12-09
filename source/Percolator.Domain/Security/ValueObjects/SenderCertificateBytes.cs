using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Serialized libsignal <c>SenderCertificate</c> (protobuf, variable length) issued by the
/// account's relay. Embeds the sender identity key, device id, registration id, and expiration;
/// verified against the channel's pinned relay signing key during sealed-sender decryption.
/// </summary>
[ByteArray(minLength: 1, maxLength: 8192)]
public sealed partial record SenderCertificateBytes;
