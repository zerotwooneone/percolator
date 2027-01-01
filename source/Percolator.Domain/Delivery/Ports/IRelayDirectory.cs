namespace Percolator.Domain.Delivery.Ports;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

public sealed record RelayDirectoryEntry(
    PublicIdentityId RelayIdentityId,
    string DisplayName,
    RelayEndpoint Endpoint,
    bool IsLocalRelayHost,
    IReadOnlyList<PublicIdentityId> LinkedOwnerIdentityIds,
    IReadOnlyList<PublicIdentityId>? EnabledOwnerIdentityIds = null,
    IdentityKey? RelaySigningPublicKey = null)
{
    public IReadOnlyList<PublicIdentityId> EnabledOwnerIdentityIds { get; init; } =
        EnabledOwnerIdentityIds ?? LinkedOwnerIdentityIds;
}

public interface IRelayDirectory
{
    Task<IReadOnlyList<RelayDirectoryEntry>> ListAsync(CancellationToken ct = default);
    Task<DomainResult<RelayDirectoryEntry>> CreateLocalRelayHostAsync(
        string displayName,
        RelayEndpoint endpoint,
        IEnumerable<PublicIdentityId> initialLinkedOwnerIds,
        CancellationToken ct = default);
    Task<DomainResult<RelayDirectoryEntry>> RegisterRemoteRelayAsync(
        RelayEndpoint endpoint,
        IdentityKey relaySigningPublicKey,
        CertificatePin? pinnedCertificate = null,
        CancellationToken ct = default);
    /// <summary>
    /// Converges a local relay host's stored endpoint onto the port the session
    /// transport actually bound — leases can land on a different port than the
    /// persisted preference, and linked personas dial the stored endpoint.
    /// </summary>
    Task<DomainResult> UpdateLocalRelayHostEndpointAsync(
        PublicIdentityId relayIdentityId,
        RelayEndpoint endpoint,
        CancellationToken ct = default);
    Task<DomainResult<RelayMailboxBinding>> LinkIdentityAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        DrainToken? drainToken = null,
        CancellationToken ct = default);
    Task<DomainResult> UnlinkIdentityAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default);
    Task<DomainResult> SetMailboxBindingStatusAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        RelayBindingStatus status,
        CancellationToken ct = default);
    Task<DomainResult<MailboxTokenTriad>> GetMailboxTokensAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default);
    /// <summary>
    /// Provision-on-connect: ensures the owner device's mailbox exists relay-side, stamping
    /// the binding's provisioned timestamp. Idempotent — skips the provisioning RPC
    /// while the binding's mark is inside the freshness window.
    /// </summary>
    Task<DomainResult> EnsureMailboxProvisionedAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default);
    Task<DomainResult> ProvisionLinkedMailboxesAsync(
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default);
}
