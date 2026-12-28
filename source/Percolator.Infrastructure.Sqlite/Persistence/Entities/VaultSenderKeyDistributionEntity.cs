namespace Percolator.Infrastructure.Persistence.Entities;

using System;

/// <summary>
/// Persists the <c>SenderKeySharedWith</c> ledger (session-flow §9.2): which recipient
/// devices have received the current sender-key chain for a group channel. Records are
/// cleared on member removal to force lazy sender-key rotation.
/// </summary>
public sealed class VaultSenderKeyDistributionEntity
{
    public Guid ChannelId { get; set; }
    public Guid RecipientIdentityId { get; set; }
    public uint RecipientDeviceId { get; set; }
    public uint ChainId { get; set; }
    public DateTimeOffset DistributedAtUtc { get; set; }
}
