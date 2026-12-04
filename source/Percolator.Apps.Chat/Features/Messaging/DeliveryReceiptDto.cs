using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Messaging;

public sealed record DeliveryReceiptDto(
    ChannelId ChannelId,
    PublicIdentityId DelivererId,
    PayloadId UpToPayloadId,
    ulong DeliveredAtUnixMs);
