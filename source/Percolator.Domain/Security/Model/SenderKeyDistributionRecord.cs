using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Security.Model;

/// <summary>
/// Records that a sender-key chain for a group has been distributed to a specific recipient device
/// (<c>SenderKeySharedWith</c> per session-flow §9.2), enabling lazy sender-key distribution.
/// </summary>
public sealed record SenderKeyDistributionRecord(
    ChannelId ChannelId,
    PublicIdentityId RecipientIdentityId,
    DeviceId RecipientDeviceId,
    SenderKeyChainId ChainId,
    DateTimeOffset DistributedAtUtc);
