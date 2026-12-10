using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Ports;

/// <summary>
/// Filters out replayed or duplicate handshake invitations to prevent CPU exhaustion.
/// </summary>
public interface IHandshakeReplayFilter
{
    bool TryRecordAndValidate(
        PublicIdentityId senderIdentityId,
        DhPublicKey initiatorEphemeralKey,
        DateTimeOffset receivedAtUtc);
}
