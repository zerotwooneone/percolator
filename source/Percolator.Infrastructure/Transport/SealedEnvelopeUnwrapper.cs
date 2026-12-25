namespace Percolator.Infrastructure.Transport;

using System;
using System.Linq;
using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Protos;
using Signal.Interop;

public sealed class SealedEnvelopeUnwrapper : ISealedEnvelopeUnwrapper
{
    private readonly ISessionWirePacker _wirePacker;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly IRelayDirectory _relayDirectory;
    private readonly NativeSealedSenderAdapter _sealedSenderAdapter;

    public SealedEnvelopeUnwrapper(
        ISessionWirePacker wirePacker,
        IDateTimeProvider timeProvider,
        ILocalIdentityKeyStore identityKeyStore,
        IRelayDirectory relayDirectory,
        NativeSealedSenderAdapter sealedSenderAdapter)
    {
        _wirePacker = wirePacker ?? throw new ArgumentNullException(nameof(wirePacker));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _sealedSenderAdapter = sealedSenderAdapter ?? throw new ArgumentNullException(nameof(sealedSenderAdapter));
    }

    public DomainResult<InboundEnvelope> Unwrap(
        MailboxEnvelope envelope,
        PublicIdentityId recipientId,
        RelayEndpoint relayEndpoint)
    {
        ArgumentNullException.ThrowIfNull(relayEndpoint);

        try
        {
            var relayEntries = _relayDirectory.ListAsync().GetAwaiter().GetResult();
            var relayEntry = relayEntries.FirstOrDefault(e => e.Endpoint == relayEndpoint);
            if (relayEntry?.RelaySigningPublicKey is not { } trustRootPublicKey)
            {
                return DomainResult<InboundEnvelope>.Failure(new DomainError(
                    "RELAY_SIGNING_KEY_MISSING",
                    $"No pinned relay signing public key found for {relayEndpoint}."));
            }

            var privKey = _identityKeyStore.GetIdentityPrivateKeyAsync(recipientId).GetAwaiter().GetResult();
            if (privKey == null)
            {
                return DomainResult<InboundEnvelope>.Failure(
                    new DomainError("NO_IDENTITY_KEY", $"No identity keypair found for recipient {recipientId}."));
            }

            try
            {
                var validationTimeUnixMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();
                var decrypted = _sealedSenderAdapter.Decrypt(
                    privKey.Span,
                    trustRootPublicKey.Span,
                    validationTimeUnixMs,
                    envelope.Ciphertext.Span);

                var senderId = PublicIdentityId.FromBytes(decrypted.SenderAci16);
                var senderDeviceId = new DeviceId(decrypted.SenderDeviceId);
                var channelId = decrypted.GroupId is { Length: 16 }
                    ? ChannelId.FromBytes(decrypted.GroupId)
                    : ChannelId.DeterministicForDirect(recipientId, senderId, relayEntry.RelayIdentityId);

                var senderCertIdentityKey = IdentityKey.FromSpan(decrypted.SenderIdentityKey32);

                switch (decrypted.MessageType)
                {
                    case SignalCrypto.CiphertextTypeWhisper:
                    {
                        var unpackResult = _wirePacker.UnpackDirectRatchetMessage(
                            channelId, recipientId, senderId, senderDeviceId, decrypted.InnerCiphertext, envelope.EnqueuedAtUtc);
                        return unpackResult.IsSuccess
                            ? DomainResult<InboundEnvelope>.Success(unpackResult.Value! with
                            {
                                SenderCertificateIdentityKey = senderCertIdentityKey,
                                ContentHint = (byte)decrypted.ContentHint,
                                MessageType = decrypted.MessageType,
                                RelayIdentityId = relayEntry.RelayIdentityId
                            })
                            : DomainResult<InboundEnvelope>.Failure(unpackResult.Error!);
                    }
                    case SignalCrypto.CiphertextTypeSenderKey:
                    {
                        var unpackResult = _wirePacker.UnpackGroupMessage(
                            channelId, recipientId, senderId, senderDeviceId, decrypted.InnerCiphertext, envelope.EnqueuedAtUtc);
                        return unpackResult.IsSuccess
                            ? DomainResult<InboundEnvelope>.Success(unpackResult.Value! with
                            {
                                SenderCertificateIdentityKey = senderCertIdentityKey,
                                ContentHint = (byte)decrypted.ContentHint,
                                MessageType = decrypted.MessageType,
                                RelayIdentityId = relayEntry.RelayIdentityId
                            })
                            : DomainResult<InboundEnvelope>.Failure(unpackResult.Error!);
                    }
                    case SignalCrypto.CiphertextTypePreKey:
                    {
                        ChannelId? groupChannelId = decrypted.GroupId is { Length: 16 }
                            ? ChannelId.FromBytes(decrypted.GroupId)
                            : null;
                        var unpackResult = _wirePacker.UnpackHandshakeMessage(
                            recipientId, senderId, senderDeviceId, decrypted.InnerCiphertext, envelope.EnqueuedAtUtc, groupChannelId);
                        return unpackResult.IsSuccess
                            ? DomainResult<InboundEnvelope>.Success(unpackResult.Value! with
                            {
                                SenderCertificateIdentityKey = senderCertIdentityKey,
                                ContentHint = (byte)decrypted.ContentHint,
                                MessageType = decrypted.MessageType,
                                RelayIdentityId = relayEntry.RelayIdentityId
                            })
                            : DomainResult<InboundEnvelope>.Failure(unpackResult.Error!);
                    }
                    case SignalCrypto.CiphertextTypePlaintext:
                    {
                        var receiptProto = DecryptionErrorReceiptProto.Parser.ParseFrom(decrypted.InnerCiphertext);
                        if (receiptProto.OriginalSenderId.Length != 16 ||
                            receiptProto.OriginalSenderDeviceId == 0 ||
                            receiptProto.OriginalTimestampUnixMs == 0)
                        {
                            return DomainResult<InboundEnvelope>.Failure(new DomainError(
                                "CORRUPTED_ENVELOPE",
                                "Decryption error receipt is missing required sender or timestamp fields."));
                        }

                        var originalSenderId = PublicIdentityId.FromBytes(receiptProto.OriginalSenderId.Span);
                        var receiptChannelId = receiptProto.HasChannelId && receiptProto.ChannelId.Length == 16
                            ? ChannelId.FromBytes(receiptProto.ChannelId.Span)
                            : channelId;
                        var receipt = new DecryptionErrorReceipt(
                            originalSenderId,
                            new DeviceId(receiptProto.OriginalSenderDeviceId),
                            receiptProto.OriginalTimestampUnixMs,
                            receiptProto.HasContentHint ? (byte)receiptProto.ContentHint : (byte)0);

                        return DomainResult<InboundEnvelope>.Success(new InboundDecryptionErrorReceiptEnvelope(
                            receiptChannelId,
                            recipientId,
                            senderId,
                            senderDeviceId,
                            receipt,
                            envelope.EnqueuedAtUtc)
                        {
                            SenderCertificateIdentityKey = senderCertIdentityKey,
                            ContentHint = (byte)decrypted.ContentHint,
                            MessageType = decrypted.MessageType
                        });
                    }
                    default:
                        return DomainResult<InboundEnvelope>.Failure(new DomainError(
                            "UNKNOWN_MESSAGE_TYPE",
                            $"Unsupported sealed sender message type: {decrypted.MessageType}."));
                }
            }
            finally
            {
                privKey.Dispose();
            }
        }
        catch (Exception ex)
        {
            return DomainResult<InboundEnvelope>.Failure(new DomainError("CORRUPTED_ENVELOPE", ex.Message));
        }
    }
}
