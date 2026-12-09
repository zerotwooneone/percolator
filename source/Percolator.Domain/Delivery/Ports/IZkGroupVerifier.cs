using Percolator.Domain.Common;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.Ports;

/// <summary>
/// Relay-side verification port for Signal Groups V2 (zkgroup)
/// <c>AuthCredentialWithPniPresentation</c>s. Implementations verify the presentation against
/// the Relay's server secret params and the group's public params, trying today's UTC midnight
/// redemption time first and falling back to yesterday's UTC midnight (2-day window), and
/// return the verified presenter's deterministic <see cref="UuidCiphertextBytes"/> for
/// zero-knowledge role/membership lookup. Presentations are not bound to any transcript
/// challenge — they prove membership/identity only.
/// </summary>
public interface IZkGroupVerifier
{
    DomainResult<UuidCiphertextBytes> VerifyPresentation(
        ZkPresentationBytes presentation,
        ServerSecretParamsBytes serverSecretParams,
        ZkGroupPublicParams groupPublicParams,
        DateTimeOffset utcNow);

    /// <summary>
    /// Returns the default UTC-day-aligned expiration epoch seconds for newly issued
    /// <c>GroupSendEndorsementsResponse</c>s.
    /// </summary>
    ulong GetDefaultGroupSendEndorsementExpiration(DateTimeOffset utcNow);

    /// <summary>
    /// Issues a serialized <c>GroupSendEndorsementsResponse</c> for all group members
    /// (each a 65-byte <see cref="UuidCiphertextBytes"/>). Implementations generate the required
    /// zkgroup randomness internally with a CSPRNG.
    /// </summary>
    DomainResult<GroupSendEndorsementsResponseBytes> IssueGroupSendEndorsements(
        ServerSecretParamsBytes serverSecretParams,
        IReadOnlyList<UuidCiphertextBytes> memberUuidCiphertexts,
        ulong expirationEpochSeconds);

    /// <summary>
    /// Verifies a serialized <c>GroupSendFullToken</c> against the exact recipient ACI set,
    /// current timestamp, and server secret params. Requires zero group id or public params.
    /// </summary>
    bool VerifyGroupSendFullToken(
        GroupSendFullTokenBytes fullToken,
        IReadOnlyList<PublicIdentityId> recipientIds,
        DateTimeOffset utcNow,
        ServerSecretParamsBytes serverSecretParams);
}
