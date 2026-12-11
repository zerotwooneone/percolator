using Percolator.Domain.Channels.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Messaging;

public sealed record DeliveryReceiptDto(
    ChannelId ChannelId,
    PayloadId UpToPayloadId,
    ulong DeliveredAtUnixMs);
