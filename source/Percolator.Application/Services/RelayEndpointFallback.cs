using Percolator.Domain.Delivery.ValueObjects;

namespace Percolator.Application.Services;

/// <summary>
/// Canonical fallback relay endpoint for ingress-side code paths that require a non-null
/// endpoint but receive envelopes constructed without one — in practice only isolated unit
/// tests that bypass <c>MailboxDrainService</c> (which always threads the trusted drain
/// target's endpoint). Production paths never hit this fallback: drain-provenance and
/// delivery routes always carry concrete endpoints.
/// </summary>
public static class RelayEndpointFallback
{
    public static readonly RelayEndpoint Canonical = RelayEndpoint.Parse("percolator://127.0.0.1:5000");
}
