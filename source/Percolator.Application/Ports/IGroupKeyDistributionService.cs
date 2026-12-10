using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

/// <summary>
/// Coordinates lazy distribution of an author's native libsignal Sender Key to active group members via
/// pairwise 1:1 Double Ratchet channels, and processes inbound sender-key distribution messages
/// through the native group cipher port.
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
    /// Deletes the local native sender-key state for the channel and clears distribution records,
    /// forcing lazy rotation on the next outbound group message. Invoked after member removal.
    /// </summary>
    ValueTask<DomainResult> InvalidateSenderKeyAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        CancellationToken ct = default);

    /// <summary>
    /// Forces redistribution of the sender's current sender-key chain to one requesting
    /// member device after a decryption-error receipt, bypassing any stale distribution
    /// record for that device. Both identities must be active group members.
    /// </summary>
    ValueTask<DomainResult> RedistributeSenderKeyAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        PublicIdentityId requestingPeerId,
        DeviceId requestingDeviceId,
        CancellationToken ct = default);

    /// <summary>
    /// Processes an inbound SKDM. Consent-gated: both the local recipient and the SKDM author
    /// must be active members of the target group, otherwise the message is rejected and the native
    /// distribution message is not processed.
    /// </summary>
    ValueTask<DomainResult> ProcessInboundDistributionAsync(
        InboundPayloadContext context,
        CancellationToken ct = default);
}
