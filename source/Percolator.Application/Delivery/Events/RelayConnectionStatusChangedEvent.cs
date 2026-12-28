using Percolator.PluginSdk.Events;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Delivery.Events;

/// <summary>Live health of an owner's mailbox drain stream on a relay.</summary>
public enum MailboxConnectionStatus { Disconnected, Connecting, Connected, Reconnecting, Failed }

/// <summary>
/// Immutable fact that a mailbox drain stream transitioned state — published by
/// <see cref="DrainScheduler"/> on stream-open, fault, backoff re-queue, and teardown
/// so the desktop rail reflects live relay health instead of persisted binding state.
/// </summary>
public sealed record RelayConnectionStatusChangedEvent(
    PublicIdentityId RelayIdentityId,
    PublicIdentityId OwnerIdentityId,
    MailboxConnectionStatus Status,
    int LatencyMs) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTimeOffset OccurredOnUtc { get; } = DateTimeOffset.UtcNow;
}
