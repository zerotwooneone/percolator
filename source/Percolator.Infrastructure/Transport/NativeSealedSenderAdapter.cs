using Signal.Interop;

namespace Percolator.Infrastructure.Transport;

/// <summary>
/// Thin stateless adapter over the native libsignal Sealed Sender operations exposed by
/// <see cref="SignalCrypto"/>. The adapter deliberately performs no bespoke framing or
/// cryptographic processing: 1:1 messages use v1 <c>0x11</c> envelopes, group broadcasts use
/// multi-recipient <c>0x23</c> envelopes, and relays slice those to per-recipient <c>0x22</c>
/// envelopes before mailboxing them.
/// </summary>
public sealed class NativeSealedSenderAdapter
{
    /// <summary>
    /// Creates a relay server certificate signed by the relay trust-root private key.
    /// </summary>
    public byte[] CreateServerCertificate(
        uint keyId,
        ReadOnlySpan<byte> serverPublicKey32,
        ReadOnlySpan<byte> trustRootPrivateKey32)
    {
        return SignalCrypto.CreateServerCertificate(keyId, serverPublicKey32, trustRootPrivateKey32);
    }

    /// <summary>
    /// Creates a sender certificate bound to one account identity device and signed by the relay.
    /// </summary>
    public byte[] CreateSenderCertificate(
        ReadOnlySpan<byte> senderAci16,
        byte senderDeviceId,
        ReadOnlySpan<byte> senderIdentityKey32,
        ulong expiresAtUnixMs,
        ReadOnlySpan<byte> serverCertificateBytes,
        ReadOnlySpan<byte> serverPrivateKey32)
    {
        return SignalCrypto.CreateSenderCertificate(
            senderAci16,
            senderDeviceId,
            senderIdentityKey32,
            expiresAtUnixMs,
            serverCertificateBytes,
            serverPrivateKey32);
    }

    /// <summary>
    /// Encrypts one already-created protocol ciphertext into a single-recipient Sealed Sender v1
    /// <c>0x11</c> envelope. Use this only for 1:1 delivery, including PQXDH pre-key messages,
    /// Double Ratchet messages, and pairwise sender-key distribution messages.
    /// </summary>
    public byte[] EncryptV1(
        ReadOnlySpan<byte> senderPrivateKey32,
        ReadOnlySpan<byte> recipientIdentityKey32,
        ReadOnlySpan<byte> senderCertificateBytes,
        byte messageType,
        uint contentHint,
        ReadOnlySpan<byte> innerCiphertext,
        ReadOnlySpan<byte> optionalGroupId = default)
    {
        return SignalCrypto.SealedSenderEncryptV1(
            senderPrivateKey32,
            recipientIdentityKey32,
            senderCertificateBytes,
            messageType,
            contentHint,
            innerCiphertext,
            optionalGroupId);
    }

    /// <summary>
    /// Encrypts one shared Sender Key ciphertext into a multi-recipient Sealed Sender v2
    /// <c>0x23</c> envelope. Use this only for group broadcasts.
    /// </summary>
    public byte[] MultiRecipientEncrypt(
        ReadOnlySpan<byte> senderPrivateKey32,
        IReadOnlyList<SignalCrypto.SealedSenderRecipientTarget> recipients,
        ReadOnlySpan<byte> senderCertificateBytes,
        byte messageType,
        uint contentHint,
        ReadOnlySpan<byte> innerCiphertext,
        ReadOnlySpan<byte> optionalGroupId = default,
        IReadOnlyList<byte[]>? excludedRecipientAcis16 = null)
    {
        return SignalCrypto.SealedSenderMultiRecipientEncrypt(
            senderPrivateKey32,
            recipients,
            senderCertificateBytes,
            messageType,
            contentHint,
            innerCiphertext,
            optionalGroupId,
            excludedRecipientAcis16);
    }

    /// <summary>
    /// Parses a multi-recipient <c>0x23</c> envelope and returns the per-recipient sliced
    /// <c>0x22</c> envelopes for relay mailboxing. Unsliced <c>0x23</c> bytes must never be
    /// passed to <see cref="Decrypt"/>.
    /// </summary>
    public IReadOnlyList<SignalCrypto.SealedSenderMrmRecipient> ParseAndSliceMrm(
        ReadOnlySpan<byte> mrmBytes)
    {
        return SignalCrypto.SealedSenderParseAndSliceMrm(mrmBytes);
    }

    /// <summary>
    /// Decrypts a received single-recipient <c>0x11</c> envelope or an already-sliced
    /// per-recipient <c>0x22</c> envelope.
    /// </summary>
    public SignalCrypto.SealedSenderDecryptedMessage Decrypt(
        ReadOnlySpan<byte> recipientPrivateKey32,
        ReadOnlySpan<byte> trustRootPublicKey32,
        ulong validationTimeUnixMs,
        ReadOnlySpan<byte> sealedBytes)
    {
        return SignalCrypto.SealedSenderDecrypt(
            recipientPrivateKey32,
            trustRootPublicKey32,
            validationTimeUnixMs,
            sealedBytes);
    }
}
