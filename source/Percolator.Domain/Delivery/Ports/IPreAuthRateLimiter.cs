namespace Percolator.Domain.Delivery.Ports;

using System.Net;

/// <summary>
/// Pre-authentication ingress rate limiting keyed on the caller's remote address.
/// Implementations key buckets by a blinding digest of the address (never the raw
/// address in RAM) and are consumed both by transport interceptors for unary RPCs
/// and inside first-frame stream authentication.
/// </summary>
public interface IPreAuthRateLimiter
{
    /// <summary>
    /// Consumes one permit from the source's ingress leaky bucket. False means the
    /// source is over budget and the call should be rejected before any work is done.
    /// A null address (no resolvable remote peer, e.g. in-proc callers) is not a
    /// bypass: all unresolvable sources share one sentinel bucket.
    /// </summary>
    bool TryConsume(IPAddress? remoteAddress);

    /// <summary>
    /// True when the source has accumulated enough recent credential failures to be
    /// throttled — callers should reject before consulting the credential store so
    /// invalid-token floods cannot exhaust the persistence connection pool.
    /// </summary>
    bool IsAuthThrottled(IPAddress? remoteAddress);

    /// <summary>Records a failed credential verification for the source address.</summary>
    void RecordAuthFailure(IPAddress? remoteAddress);
}
