using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Application.Delivery.Ports;

/// <summary>
/// Live session over an authenticated bidirectional mailbox stream. The server
/// re-delivers unacknowledged envelopes, so acknowledgement means durable local
/// receipt — never "processed".
/// </summary>
public interface IMailboxStreamSession : IAsyncDisposable
{
    /// <summary>Ordered envelopes as they arrive; completes when the stream ends.</summary>
    IAsyncEnumerable<QueuedMailboxEnvelope> Envelopes { get; }

    /// <summary>
    /// Relay-reported server time captured when the stream opened, when the relay supplies it;
    /// <c>null</c> otherwise. Surfaced for clock-skew diagnostics — never trusted as a local
    /// time source.
    /// </summary>
    DateTimeOffset? ServerTimeUtc { get; }

    /// <summary>True when the relay reports the device mailbox backlog fully drained.</summary>
    bool IsQueueEmpty { get; }

    /// <summary>
    /// The device this stream drains. Because drain tokens are per-device, each open stream is
    /// bound to exactly one of the account's devices; inbound envelopes unwrapped from this
    /// stream inherit this as their target device.
    /// </summary>
    Domain.Identities.ValueObjects.DeviceId LocalDeviceId { get; }

    /// <summary>Deletes <paramref name="queueId"/> from the relay queue after durable local persistence.</summary>
    Task<DomainResult> AcknowledgeAsync(MailboxQueueId queueId, CancellationToken ct = default);
}
