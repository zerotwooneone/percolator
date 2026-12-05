using Percolator.SourceGenerators;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// The 65-byte deterministic Signal Groups V2 (zkgroup) <c>UuidCiphertext</c> of a member's ACI
/// under a group's secret params. Matches <c>SignalCrypto.UuidCiphertextLength</c> and enables
/// zero-knowledge role/membership enforcement on the blind Relay: equality of ciphertexts is
/// equality of members without ever exposing plaintext identities.
/// </summary>
[ByteArray(length: 65)]
public sealed partial record UuidCiphertextBytes;
