using Percolator.Domain.Common;
using Percolator.Domain.Security.ValueObjects;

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
}
