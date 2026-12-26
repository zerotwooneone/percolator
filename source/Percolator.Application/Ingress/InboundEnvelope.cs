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

    /// <summary>
    /// Long-term identity key authenticated by the sender certificate during sealed-sender
    /// unwrapping. Ingress uses this for contact-pin and first-contact handshake validation.
    /// </summary>
    public IdentityKey? SenderCertificateIdentityKey { get; init; }

    /// <summary>Sealed-sender content hint carried by the decrypted native content.</summary>
    public byte ContentHint { get; init; }

    /// <summary>Native sealed-sender ciphertext message type.</summary>
    public byte MessageType { get; init; }

    /// <summary>
    /// The trusted local relay endpoint the envelope was drained from, threaded by
    /// <c>MailboxDrainService</c> for every unwrapped envelope. Scopes per-relay ratchet
    /// sessions, device registrations, and pairwise locks. Null only for envelopes
    /// constructed outside the drain path (unit tests); production call sites fall back
    /// to channel resolution or a canonical test endpoint when absent.
    /// </summary>
    public RelayEndpoint? RelayEndpoint { get; init; }

    /// <summary>
    /// Canonical relay identity (derived from the relay's pinned signing key) that delivered the
    /// envelope, stamped by <c>MailboxDrainService</c>/<c>SealedEnvelopeUnwrapper</c> from the
    /// draining relay's registration. Null only for envelopes constructed outside the drain path.
    /// </summary>
    public PublicIdentityId? RelayIdentityId { get; init; }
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
    RegistrationId SenderRegistrationId,
    ChannelId? GroupChannelId = null)
    : InboundEnvelope(GroupChannelId ?? new ChannelId(), RecipientIdentityId, SenderIdentityId, SenderDeviceId, ReceivedAtUtc);

/// <summary>
/// Plaintext best-effort control receipt emitted by a peer that could not decrypt one of
/// this node's earlier direct or group messages. The receipt never carries plaintext.
/// </summary>
public sealed record InboundDecryptionErrorReceiptEnvelope(
    ChannelId ChannelId,
    PublicIdentityId RecipientIdentityId,
    PublicIdentityId SenderIdentityId,
    DeviceId SenderDeviceId,
    DecryptionErrorReceipt Receipt,
    DateTimeOffset ReceivedAtUtc)
    : InboundEnvelope(ChannelId, RecipientIdentityId, SenderIdentityId, SenderDeviceId, ReceivedAtUtc);
