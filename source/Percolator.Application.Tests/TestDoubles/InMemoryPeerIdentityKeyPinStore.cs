using Percolator.Application.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryPeerIdentityKeyPinStore : IPeerIdentityKeyPinStore
{
    private readonly Dictionary<(PublicIdentityId Owner, PublicIdentityId Peer), IdentityKey> _pins = new();

    public Task<IdentityKey?> GetPinnedKeyAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        CancellationToken ct = default)
    {
        return Task.FromResult(_pins.TryGetValue((localOwnerId, peerId), out var existing) ? existing : null);
    }

    public Task<IdentityPinOutcome> VerifyOrPinAsync(
        PublicIdentityId localOwnerId,
        PublicIdentityId peerId,
        IdentityKey observedKey,
        DateTimeOffset observedAtUtc,
        CancellationToken ct = default)
    {
        if (!_pins.TryGetValue((localOwnerId, peerId), out var existing))
        {
            _pins[(localOwnerId, peerId)] = observedKey;
            return Task.FromResult(IdentityPinOutcome.PinnedFirstUse);
        }

        return Task.FromResult(existing.Equals(observedKey)
            ? IdentityPinOutcome.MatchedExisting
            : IdentityPinOutcome.KeyMismatch);
    }
}
