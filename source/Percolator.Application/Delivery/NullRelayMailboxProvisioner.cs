using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Delivery;

/// <summary>
/// Placeholder <see cref="IRelayMailboxProvisioner"/> used until the gRPC provisioner is wired.
/// All operations report <c>PROVISIONER_UNAVAILABLE</c> so callers fail deterministically.
/// </summary>
public sealed class NullRelayMailboxProvisioner : IRelayMailboxProvisioner
{
    private static DomainResult Unavailable() => DomainResult.Failure(
        new DomainError("PROVISIONER_UNAVAILABLE", "No relay mailbox provisioner is configured."));

    public Task<DomainResult<IdentityKey>> ProbeRelayIdentityAsync(
        RelayEndpoint endpoint,
        CancellationToken ct = default)
        => Task.FromResult(DomainResult<IdentityKey>.Failure(
            new DomainError("PROVISIONER_UNAVAILABLE", "No relay mailbox provisioner is configured.")));

    public Task<DomainResult<MailboxProvisioningStatus>> ProvisionMailboxAsync(
        PublicIdentityId ownerIdentityId,
        PublicIdentityId relayIdentityId,
        RelayEndpoint endpoint,
        MailboxTokenTriad tokens,
        CancellationToken ct = default)
        => Task.FromResult(DomainResult<MailboxProvisioningStatus>.Failure(
            new DomainError("PROVISIONER_UNAVAILABLE", "No relay mailbox provisioner is configured.")));

    public Task<DomainResult> PublishPreKeyBundleAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        RelayEndpoint endpoint,
        MailboxTokenTriad tokens,
        uint newOneTimePreKeyCount,
        uint newPqOneTimePreKeyCount,
        CancellationToken ct = default)
        => Task.FromResult(Unavailable());

    public Task<DomainResult<RelayPreKeyStatus>> GetPreKeyStatusAsync(
        DeviceId deviceId,
        RelayEndpoint endpoint,
        MailboxTokenTriad tokens,
        CancellationToken ct = default)
        => Task.FromResult(DomainResult<RelayPreKeyStatus>.Failure(
            new DomainError("PROVISIONER_UNAVAILABLE", "No relay mailbox provisioner is configured.")));
}
