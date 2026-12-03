using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

/// <summary>
/// Coordinates lazy distribution of an author's GroupSenderKey to active group members via
/// pairwise 1:1 Double Ratchet channels, and processes inbound sender key distribution messages
/// to instantiate GroupReceiverSessions.
/// </summary>
public interface IGroupKeyDistributionService
{
    /// <summary>
    /// Lazily distributes the sender's current sender-key chain to every active group member
    /// that has not yet received this chain. Invoked before encrypting each outbound group message.
    /// Establishes on-demand pairwise sessions with co-members when needed (no contact-approval ceremony).
    /// Never distributes to invited/declined/expired members or to the sender themselves.
    /// </summary>
    ValueTask<DomainResult> EnsureSenderKeyDistributedAsync(
        GroupChannel group,
        PublicIdentityId senderId,
        CancellationToken ct = default);

    /// <summary>
    /// Deletes the local sender-key ratchet for the channel and clears distribution records,
    /// forcing lazy rotation on the next outbound group message. Invoked after member removal.
    /// </summary>
    ValueTask<DomainResult> InvalidateSenderKeyAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        CancellationToken ct = default);

    /// <summary>
    /// Processes an inbound SKDM. Consent-gated: both the local recipient and the SKDM author
    /// must be active members of the target group, otherwise the message is rejected and no
    /// receiver session is persisted.
    /// </summary>
    ValueTask<DomainResult> ProcessInboundDistributionAsync(
        InboundPayloadContext context,
        CancellationToken ct = default);
}