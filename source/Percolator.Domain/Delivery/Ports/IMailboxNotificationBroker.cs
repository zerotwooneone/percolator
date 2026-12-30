namespace Percolator.Domain.Delivery.Ports;

using System;
using System.Threading.Channels;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// Live-envelope notification fanout for connected mailbox streams. Notification is
/// best-effort: publishers persist before publishing and pushes go via TryWrite, so
/// a full channel drops only the live copy — the envelope still arrives on the next
/// connect's initial replay. Implementations are in-process only; multi-instance
/// fanout (e.g. Postgres LISTEN/NOTIFY) is a separate provider behind this port.
/// </summary>
public interface IMailboxNotificationBroker
{
    /// <summary>Registers a live-envelope subscriber; dispose to unsubscribe.</summary>
    IDisposable Subscribe(RelayDeviceAccountId account, ChannelWriter<RelayQueuedEnvelopeRecord> writer);

    /// <summary>Pushes an already-persisted envelope to the account's live subscribers.</summary>
    void Publish(RelayDeviceAccountId account, RelayQueuedEnvelopeRecord envelope);

    /// <summary>Ends the account's active stream, if any. Used for credential revocation
    /// (unlink, delete, drain-token rotation) — the displaced subscriber's channel completes.</summary>
    bool Disconnect(RelayDeviceAccountId account);
}
