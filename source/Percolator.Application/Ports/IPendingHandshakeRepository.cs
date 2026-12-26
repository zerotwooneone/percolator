using Percolator.Application.Ingress;
using Percolator.Domain.Identities;

namespace Percolator.Application.Ports;

/// <summary>
/// Infrastructure port for storing inbound handshake envelopes that are awaiting user contact approval.
/// Preserves piggybacked greeting messages and key material across application restarts.
/// Rows are keyed by (RecipientIdentityId, RelayIdentityId, SenderIdentityId, SenderDeviceId) so the
/// same unapproved sender cannot overwrite one device's quarantined handshake with another's.
/// </summary>
public interface IPendingHandshakeRepository
{
    /// <summary>
    /// Bound on quarantined rows per (recipient, sender) pair across all relays — matching
    /// Signal's linked-device limit — so an unapproved stranger can never store unbounded blobs.
    /// Inserting beyond the cap evicts (zeroizes + deletes) the oldest row by <c>CreatedAtUtc</c>.
    /// </summary>
    public const int MaxPendingHandshakesPerSender = 5;

    Task SavePendingHandshakeAsync(PublicIdentityId recipientId, PublicIdentityId senderId, InboundHandshakeEnvelope envelope, CancellationToken ct = default);
    Task<IReadOnlyList<InboundHandshakeEnvelope>> GetPendingHandshakesAsync(PublicIdentityId recipientId, PublicIdentityId senderId, CancellationToken ct = default);
    Task DeletePendingHandshakesAsync(PublicIdentityId recipientId, PublicIdentityId senderId, CancellationToken ct = default);
}
