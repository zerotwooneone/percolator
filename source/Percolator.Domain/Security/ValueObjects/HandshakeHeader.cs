using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Cryptographic header transmitted on the wire alongside the initial encrypted payload during a PQXDH handshake.
/// </summary>
public sealed record HandshakeHeader(
    IdentityKey SenderIdentityKey,
    DhPublicKey SenderEphemeralKey,
    uint SignedPreKeyId,
    uint? OneTimePreKeyId,
    PqPreKeyId PqPreKeyId,
    PqKemCiphertextBytes PqKemCiphertext,
    RegistrationId SenderRegistrationId);
