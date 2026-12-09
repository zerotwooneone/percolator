using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ingress;

public abstract record InboundEnvelope(
    ChannelId ChannelId,
    PublicIdentityId RecipientIdentityId,
    PublicIdentityId SenderIdentityId,
    DeviceId SenderDeviceId,
    DateTimeOffset ReceivedAtUtc)
{
    /// <summary>
    /// The local device the envelope was delivered to, threaded from the device-specific
    /// mailbox stream. Null only for envelopes whose provenance predates stream-device binding.
    /// </summary>
    public DeviceId? RecipientDeviceId { get; init; }
}

public sealed record InboundDirectEnvelope(
    ChannelId ChannelId,
    PublicIdentityId RecipientIdentityId,
    PublicIdentityId SenderIdentityId,
    DeviceId SenderDeviceId,
    RatchetHeader Header,
    ReadOnlyMemory<byte> Ciphertext,
    DateTimeOffset ReceivedAtUtc)
    : InboundEnvelope(ChannelId, RecipientIdentityId, SenderIdentityId, SenderDeviceId, ReceivedAtUtc);

public sealed record InboundGroupEnvelope(
    ChannelId ChannelId,
    PublicIdentityId RecipientIdentityId,
    PublicIdentityId AuthorIdentityId,
    DeviceId AuthorDeviceId,
    SenderKeyMessageBytes SenderKeyMessage,
    DateTimeOffset ReceivedAtUtc)
    : InboundEnvelope(ChannelId, RecipientIdentityId, AuthorIdentityId, AuthorDeviceId, ReceivedAtUtc);

public sealed record InboundHandshakeEnvelope(
    PublicIdentityId RecipientIdentityId,
    PublicIdentityId SenderIdentityId,
    DeviceId SenderDeviceId,
    IdentityKey SenderIdentityKey,
    DhPublicKey SenderEphemeralKey,
    uint SignedPreKeyId,
    uint? OneTimePreKeyId,
    PqPreKeyId PqPreKeyId,
    PqKemCiphertextBytes PqKemCiphertext,
    ReadOnlyMemory<byte> EncryptedPayload,
    DateTimeOffset ReceivedAtUtc,
    RelayEndpoint? RelayEndpoint = null)
    : InboundEnvelope(new ChannelId(), RecipientIdentityId, SenderIdentityId, SenderDeviceId, ReceivedAtUtc);
