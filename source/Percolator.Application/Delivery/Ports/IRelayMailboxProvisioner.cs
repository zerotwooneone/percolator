using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Delivery.Ports;

/// <summary>
/// Mailbox registration and hosted pre-key publication against a relay. Envelope
/// retrieval lives on <see cref="IRelayMailboxClient"/> — a provisioner performs
/// one-shot, drain-token-authenticated writes only.
/// </summary>
public interface IRelayMailboxProvisioner
{
    /// <summary>
    /// Unauthenticated relay-identity probe for TOFU registration: challenges the relay
    /// for its Ed25519 signing public key and verifies the proof-of-possession signature.
    /// </summary>
    Task<DomainResult<IdentityKey>> ProbeRelayIdentityAsync(
        RelayEndpoint endpoint,
        CancellationToken ct = default);

    /// <summary>
    /// Registers the mailbox with the relay. <see cref="MailboxProvisioningStatus.PendingApproval"/>
    /// is a recoverable outcome — the registration is queued for operator moderation,
    /// no credentials were bound, and retrying with the same token triad re-drives
    /// registration after approval.
    /// </summary>
    Task<DomainResult<MailboxProvisioningStatus>> ProvisionMailboxAsync(
        PublicIdentityId ownerIdentityId,
        PublicIdentityId relayIdentityId,
        RelayEndpoint endpoint,
        MailboxTokenTriad tokens,
        CancellationToken ct = default);

    Task<DomainResult> PublishPreKeyBundleAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        RelayEndpoint endpoint,
        MailboxTokenTriad tokens,
        uint newOneTimePreKeyCount,
        uint newPqOneTimePreKeyCount,
        CancellationToken ct = default);

    Task<DomainResult<RelayPreKeyStatus>> GetPreKeyStatusAsync(
        DeviceId deviceId,
        RelayEndpoint endpoint,
        MailboxTokenTriad tokens,
        CancellationToken ct = default);
}
