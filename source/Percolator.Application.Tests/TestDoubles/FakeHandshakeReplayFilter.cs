using Percolator.Application.Ports;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class FakeHandshakeReplayFilter : IHandshakeReplayFilter
{
    private readonly HashSet<(PublicIdentityId Sender, DhPublicKey EphemeralKey)> _seen = [];
    public bool AllowAll { get; set; } = false;

    public bool TryRecordAndValidate(
        PublicIdentityId senderIdentityId,
        DhPublicKey initiatorEphemeralKey,
        DateTimeOffset receivedAtUtc)
    {
        if (AllowAll) return true;
        return _seen.Add((senderIdentityId, initiatorEphemeralKey));
    }
}
