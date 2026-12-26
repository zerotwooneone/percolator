using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Security.Model;

/// <summary>
/// Retained PQXDH initiation context while an active local session remains unacknowledged:
/// every outgoing message until the peer's first reply is wrapped in a PreKey envelope so
/// the responder can always reconstruct the session (populated in INT-REF-04D).
/// </summary>
public sealed record UnacknowledgedPreKeyState(
    IdentityKey LocalIdentityKey,
    DhPublicKey BaseKey,
    SignedPreKeyId SignedPreKeyId,
    uint? OneTimePreKeyId,
    PqPreKeyId PqPreKeyId,
    PqKemCiphertextBytes PqKemCiphertext,
    DateTimeOffset EstablishedAtUtc,
    RegistrationId SenderRegistrationId)
{
    /// <summary>
    /// Reassembles the wire <see cref="HandshakeHeader"/> this pending initiation wraps
    /// outgoing messages with until the peer's first reply clears it — single source of
    /// truth for the stored-state → wire-field mapping.
    /// </summary>
    public HandshakeHeader ToHandshakeHeader()
        => new(LocalIdentityKey, BaseKey, SignedPreKeyId.Value, OneTimePreKeyId, PqPreKeyId, PqKemCiphertext, SenderRegistrationId);
}
