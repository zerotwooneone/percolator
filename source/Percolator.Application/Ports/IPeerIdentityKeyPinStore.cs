using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Ports;

public enum IdentityPinOutcome
{
    PinnedFirstUse = 0,
    MatchedExisting = 1,
    KeyMismatch = 2
}

public interface IPeerIdentityKeyPinStore
{
    Task<IdentityPinOutcome> VerifyOrPinAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey observedKey,
        DateTimeOffset observedAtUtc,
        CancellationToken ct = default);
}
