namespace Percolator.Domain.Delivery;

/// <summary>
/// Shared relay-mailbox constants. Queued envelopes carry a mandatory expiry so a
/// mailbox can never accumulate immortal rows — Signal's mandatory message TTL parity.
/// </summary>
public static class RelayMailboxDefaults
{
    /// <summary>Default envelope expiry applied when a caller omits one.</summary>
    public static readonly TimeSpan DefaultEnvelopeTtl = TimeSpan.FromDays(30);
}
