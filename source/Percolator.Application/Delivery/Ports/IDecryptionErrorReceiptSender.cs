namespace Percolator.Application.Delivery.Ports;

using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Driven port for best-effort plaintext decryption-error control traffic. Infrastructure
/// implementations enqueue the receipt directly with PLAINTEXT_CONTENT and disappearing
/// delivery flags; this path intentionally bypasses the durable outbox.
/// </summary>
public interface IDecryptionErrorReceiptSender
{
    Task<DomainResult> SendReceiptAsync(
        RelayEndpoint endpoint,
        PublicIdentityId recipientId,
        DeviceId recipientDeviceId,
        ChannelId channelId,
        DecryptionErrorReceipt receipt,
        CancellationToken ct = default);
}
