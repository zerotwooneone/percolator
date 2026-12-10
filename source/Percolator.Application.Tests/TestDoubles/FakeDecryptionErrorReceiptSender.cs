using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class FakeDecryptionErrorReceiptSender : IDecryptionErrorReceiptSender
{
    public int SendCount { get; private set; }
    public RelayEndpoint? LastEndpoint { get; private set; }
    public PublicIdentityId? LastRecipientId { get; private set; }
    public DeviceId LastRecipientDeviceId { get; private set; }
    public ChannelId LastChannelId { get; private set; }
    public DecryptionErrorReceipt? LastReceipt { get; private set; }
    public DomainResult ResultToReturn { get; set; } = DomainResult.Success();

    public Task<DomainResult> SendReceiptAsync(
        RelayEndpoint endpoint,
        PublicIdentityId recipientId,
        DeviceId recipientDeviceId,
        ChannelId channelId,
        DecryptionErrorReceipt receipt,
        CancellationToken ct = default)
    {
        SendCount++;
        LastEndpoint = endpoint;
        LastRecipientId = recipientId;
        LastRecipientDeviceId = recipientDeviceId;
        LastChannelId = channelId;
        LastReceipt = receipt;
        return Task.FromResult(ResultToReturn);
    }
}
