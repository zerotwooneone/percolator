// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Transports.Models;

using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;

/// <summary>
/// Presentation wrapper for a <see cref="Application.Delivery.RelayScanCandidate"/> —
/// endpoint plus a short rendering of the relay's proved identity so the user can
/// pick between multiple verified relays found on one host.
/// </summary>
public sealed record RelayScanCandidateItem(RelayEndpoint Endpoint, PublicIdentityId RelayIdentityId)
{
    public string EndpointText => Endpoint.HostPort;

    /// <summary>First 8 hex chars of the relay identity.</summary>
    public string ShortRelayId => RelayIdentityId.Value.ToString("N")[..8];

    public override string ToString() => $"{Endpoint.HostPort} — relay {ShortRelayId}";
}
