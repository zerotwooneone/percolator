namespace Percolator.Infrastructure.Persistence.Entities;

using System;

public sealed class PeerProfileEntity
{
    public Guid OwnerIdentityId { get; set; }
    public Guid PeerId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? StatusBio { get; set; }
    public byte[]? AvatarReferenceBlob { get; set; }
    public uint Revision { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class PeerProfileSnapshotEntity
{
    public Guid OwnerIdentityId { get; set; }
    public Guid PeerId { get; set; }
    public string SourceEndpoint { get; set; } = string.Empty;
    public int SourceType { get; set; } // 2 = Relay
    public byte[] BlindedLocator { get; set; } = Array.Empty<byte>();
    public byte[] MetadataBlob { get; set; } = Array.Empty<byte>();
    public DateTimeOffset LastObservedAtUtc { get; set; }
}

public sealed class PeerMailboxRoutingEntity
{
    public Guid OwnerIdentityId { get; set; }
    public Guid PeerId { get; set; }
    public Guid RelayIdentityId { get; set; }
    public string RelayEndpoint { get; set; } = string.Empty;
    public byte[] DeliveryToken { get; set; } = Array.Empty<byte>();
    public DateTimeOffset LastObservedAtUtc { get; set; }
    public DateTimeOffset? LastSuccessAtUtc { get; set; }
    public DateTimeOffset? BackpressureCooldownUntilUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
