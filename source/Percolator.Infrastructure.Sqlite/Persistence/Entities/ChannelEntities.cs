namespace Percolator.Infrastructure.Persistence.Entities;

using System;

/// <summary>Named values for <see cref="ChatChannelEntity.Type"/>.</summary>
public static class ChatChannelTypes
{
    public const int Direct = 0;
    public const int Group = 1;
}

public sealed class ChatChannelEntity
{
    public Guid Id { get; set; }
    public int Type { get; set; } // see ChatChannelTypes
    public string Name { get; set; } = string.Empty;
    public Guid? OwnerIdentityId { get; set; }
    public Guid? RemotePeerId { get; set; }
    public uint? CurrentEpoch { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset LastActivityUtc { get; set; }
    public int Status { get; set; } // 0 = Active, 1 = PendingAcceptance
    public string? RelayEndpoint { get; set; }
    public Guid? RelayIdentityId { get; set; }
    public uint? DisappearingMessageTimerSeconds { get; set; }

    /// <summary>Free-text group description (Signal GV2 parity); NULL when unset.</summary>
    public string? GroupDescription { get; set; }

    /// <summary>
    /// Serialized avatar blob reference (protobuf). NULL means no custom avatar —
    /// clients fall back to a deterministic identicon.
    /// </summary>
    public byte[]? GroupAvatarSerializedReference { get; set; }
    public long? GroupAvatarPlaintextSizeBytes { get; set; }
    public string? GroupAvatarMimeType { get; set; }
    public int? GroupAvatarWidth { get; set; }
    public int? GroupAvatarHeight { get; set; }
}

public sealed class ChatChannelMemberEntity
{
    public Guid ChannelId { get; set; }
    public Guid MemberIdentityId { get; set; }
    public int Role { get; set; } // 0 = Admin, 1 = Member
    public int MembershipStatus { get; set; } // 0 = Active, 1 = Invited, 2 = Declined, 3 = Expired
    public Guid? InvitedByIdentityId { get; set; }
    public uint? JoinedAtEpoch { get; set; }
    public DateTimeOffset? StateChangedAtUtc { get; set; }
    public byte[]? MemberProfileKey { get; set; }
    public byte[]? MemberIdentityPublicKey { get; set; }
    public uint? MemberProfileRevision { get; set; }
    public byte[]? MemberProfileSignature { get; set; }
}

public sealed class ChatChannelPayloadEntity
{
    public Guid Id { get; set; }
    public Guid ChannelId { get; set; }
    public Guid AuthorId { get; set; }
    public uint AuthorDeviceId { get; set; }
    public byte[] EncryptedPayload { get; set; } = Array.Empty<byte>();
    public DateTimeOffset SentAtUtc { get; set; }
}
