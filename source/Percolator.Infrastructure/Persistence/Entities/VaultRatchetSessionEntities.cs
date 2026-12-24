namespace Percolator.Infrastructure.Persistence.Entities;

using System;

public sealed class VaultRatchetSessionEntity
{
    public string SessionId { get; set; } = string.Empty;
    public Guid OwnerIdentityId { get; set; }
    public uint OwnerDeviceId { get; set; }
    public Guid RemotePeerId { get; set; }
    public uint RemoteDeviceId { get; set; }
    public string RelayEndpoint { get; set; } = string.Empty;
    public byte[] RootKey { get; set; } = Array.Empty<byte>();
    public byte[]? SendChainKey { get; set; }
    public byte[]? RecvChainKey { get; set; }
    public byte[]? LocalEphemeralPriv { get; set; }
    public byte[]? LocalEphemeralPub { get; set; }
    public byte[]? RemoteEphemeralPub { get; set; }
    public uint SendingCounter { get; set; }
    public uint ReceivingCounter { get; set; }
    public uint PreviousChainLength { get; set; }
    public byte[]? RatchetStateBlob { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class VaultSenderKeyRecordEntity
{
    public Guid ChannelId { get; set; }
    public Guid SenderIdentityId { get; set; }
    public uint SenderDeviceId { get; set; }
    public byte[] RecordBytes { get; set; } = Array.Empty<byte>();
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class VaultGroupCredentialsEntity
{
    public Guid ChannelId { get; set; }
    public byte[] MasterKey { get; set; } = Array.Empty<byte>();
    public byte[] GroupPublicParams { get; set; } = Array.Empty<byte>();
    public uint CurrentEpoch { get; set; }
    public byte[]? LocalBlobKey { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class VaultAuthCredentialEntity
{
    public string RelayEndpoint { get; set; } = string.Empty;
    public Guid OwnerIdentityId { get; set; }
    public long RedemptionTimeEpochSeconds { get; set; }
    public byte[] ServerPublicParams { get; set; } = Array.Empty<byte>();
    public byte[] Credential { get; set; } = Array.Empty<byte>();
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public sealed class VaultPendingHandshakeEntity
{
    public Guid RecipientIdentityId { get; set; }
    public Guid SenderIdentityId { get; set; }
    public byte[] EnvelopePayload { get; set; } = Array.Empty<byte>();
    public DateTimeOffset CreatedAtUtc { get; set; }
}
