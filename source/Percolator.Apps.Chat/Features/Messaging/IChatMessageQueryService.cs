using Percolator.Domain.Channels.ValueObjects;

namespace Percolator.Apps.Chat.Features.Messaging;

public interface IChatMessageQueryService
{
    Task<IReadOnlyList<ChatMessageReadModel>> GetMessagesAsync(
        ChannelId channelId,
        MessagePageCursor? before,
        int limit,
        ulong currentTimestampMs,
        CancellationToken ct = default);
}
