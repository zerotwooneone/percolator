namespace Percolator.Apps.Chat.Features.Messaging;

using Percolator.Application.Connections.Events;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.PluginSdk.Events;

/// <summary>
/// Inserts a local SafetyNumberChanged notice message into every 1:1 and group channel
/// affected by a peer identity-key rotation (SYS-KEY-CHANGE-TRUST-HALT). Activation is
/// owned by <see cref="ChatPlugin"/>: the subscription lives as long as the plugin's
/// session scope. All dependencies are singletons — no scope factory needed.
/// </summary>
public sealed class SafetyNumberNoticeService : IDisposable
{
    public const string NoticeContent =
        "Safety number changed — review it in the conversation inspector.";

    private readonly IChannelRepository _channelRepository;
    private readonly IChatMessageRepository _chatMessageRepository;
    private readonly IEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;
    private readonly IDisposable _subscription;

    public SafetyNumberNoticeService(
        IEventSubscriber eventSubscriber,
        IEventPublisher eventPublisher,
        IChannelRepository channelRepository,
        IChatMessageRepository chatMessageRepository,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(eventSubscriber);
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _channelRepository = channelRepository ?? throw new ArgumentNullException(nameof(channelRepository));
        _chatMessageRepository = chatMessageRepository ?? throw new ArgumentNullException(nameof(chatMessageRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        _subscription = eventSubscriber.Subscribe<PeerIdentityKeyChangedEvent>(OnKeyChangedAsync);
    }

    public void Dispose() => _subscription.Dispose();

    private async ValueTask OnKeyChangedAsync(PeerIdentityKeyChangedEvent evt, CancellationToken ct)
    {
        var affected = new List<ChannelId>();

        var directs = await _channelRepository
            .GetDirectChannelsByPeerAsync(evt.OwnerIdentityId, evt.PeerId, ct)
            .ConfigureAwait(false);
        affected.AddRange(directs.Select(d => d.Id));

        var groups = await _channelRepository
            .GetAllGroupsForOwnerAsync(evt.OwnerIdentityId, ct)
            .ConfigureAwait(false);
        affected.AddRange(groups
            .Where(g => g.Members.Any(m => m.IsActive && m.Id == evt.PeerId))
            .Select(g => g.Id));

        var now = _timeProvider.GetUtcNow();
        var nowMs = (ulong)now.ToUnixTimeMilliseconds();
        foreach (var channelId in affected.Distinct())
        {
            var message = new ChatMessage(
                PayloadId.New(),
                channelId,
                evt.PeerId,
                nowMs,
                NoticeContent,
                receivedAtUnixMs: nowMs);
            await _chatMessageRepository.AddAsync(message, ct).ConfigureAwait(false);
            await _eventPublisher.PublishAsync(
                new ChannelPayloadAppendedEvent(channelId, message.Id, now, evt.OwnerIdentityId, evt.PeerId), ct)
                .ConfigureAwait(false);
        }
    }
}
