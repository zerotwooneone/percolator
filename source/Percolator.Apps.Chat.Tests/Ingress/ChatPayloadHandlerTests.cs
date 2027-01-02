using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Apps.Chat.Ingress;
using Percolator.Apps.Chat.Tests.TestDoubles;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using System.Security.Cryptography;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.Ingress;

[TestFixture]
public class ChatPayloadHandlerTests
{
    private InMemoryChatMessageRepository _chatRepo = null!;
    private InMemoryChannelRepository _channelRepo = null!;
    private InMemoryGroupInvitationRepository _invitationRepo = null!;
    private InMemoryUnknownGroupCache _unknownGroupCache = null!;
    private TestPayloadSerializer _serializer = null!;
    private FakeDateTimeProvider _timeProvider = null!;
    private InMemoryPeerProfileRepository _peerProfileRepo = null!;
    private FakeProfileDeliveryClient _profileDeliveryClient = null!;
    private FakeProfileManager _profileManager = null!;
    private ChatTestCryptoEngine _cryptoEngine = null!;
    private TestPayloadSender _payloadSender = null!;
    private FakePeerMailboxRoutingRepository _peerMailboxRoutingRepo = null!;
    private RecordingEventPublisher _eventPublisher = null!;
    private InMemoryPeerIntroductionConsentRepository _introConsentRepo = null!;
    private InMemoryPeerContactRepository _contactRepo = null!;
    private FakeGroupLifecycleService _groupLifecycleService = null!;
    private FakeRelayDirectory _relayDirectory = null!;
    private FakeBlobStorageService _blobStorage = null!;
    private ChatPayloadHandler _sut = null!;

    [SetUp]
    public void SetUp()
    {
        _chatRepo = new InMemoryChatMessageRepository();
        _channelRepo = new InMemoryChannelRepository();
        _invitationRepo = new InMemoryGroupInvitationRepository();
        _unknownGroupCache = new InMemoryUnknownGroupCache();
        _serializer = new TestPayloadSerializer();
        _timeProvider = new FakeDateTimeProvider(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        _peerProfileRepo = new InMemoryPeerProfileRepository();
        _profileDeliveryClient = new FakeProfileDeliveryClient();
        _profileManager = new FakeProfileManager();
        _cryptoEngine = new ChatTestCryptoEngine();
        _payloadSender = new TestPayloadSender();
        _peerMailboxRoutingRepo = new FakePeerMailboxRoutingRepository();
        _eventPublisher = new RecordingEventPublisher();
        _introConsentRepo = new InMemoryPeerIntroductionConsentRepository();
        _contactRepo = new InMemoryPeerContactRepository();

        _groupLifecycleService = new FakeGroupLifecycleService();
        _relayDirectory = new FakeRelayDirectory();
        _blobStorage = new FakeBlobStorageService();

        _sut = new ChatPayloadHandler(
            _chatRepo,
            _channelRepo,
            _invitationRepo,
            _serializer,
            _timeProvider,
            _payloadSender,
            _unknownGroupCache,
            blobStorage: _blobStorage,
            _peerProfileRepo,
            _profileDeliveryClient,
            _profileManager,
            _cryptoEngine,
            _peerMailboxRoutingRepo,
            _eventPublisher,
            _introConsentRepo,
            _contactRepo,
            _groupLifecycleService,
            _relayDirectory,
            ConfirmerFactory.Create(_channelRepo),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ChatPayloadHandler>.Instance);
    }


    [Test]
    public async Task HandleInboundAsync_PublishesAppendEvent_OnlyAfterMessageIsStored()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var msgDto = new ChatMessageDto(
            msgId,
            channel.Id,
            _timeProvider.UtcNowUnixMs,
            "Inbound text from remote peer",
            Array.Empty<MentionDto>(),
            null,
            null,
            Array.Empty<MediaAttachmentDto>(),
            null);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.Message,
            _serializer.Serialize(msgDto),
            new byte[128]);
        var rawPayload = _serializer.Serialize(envelope);

        var context = new InboundPayloadContext(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            rawPayload,
            _timeProvider.UtcNow);

        var orderingProbe = new AppendEventOrderingProbe(_chatRepo);
        var sut = new ChatPayloadHandler(
            _chatRepo,
            _channelRepo,
            _invitationRepo,
            _serializer,
            _timeProvider,
            _payloadSender,
            _unknownGroupCache,
            blobStorage: _blobStorage,
            _peerProfileRepo,
            _profileDeliveryClient,
            _profileManager,
            _cryptoEngine,
            _peerMailboxRoutingRepo,
            orderingProbe,
            _introConsentRepo,
            _contactRepo,
            _groupLifecycleService,
            _relayDirectory,
            ConfirmerFactory.Create(_channelRepo),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ChatPayloadHandler>.Instance);

        var result = await sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue(result.Error.Code + ": " + result.Error.Description);
        orderingProbe.PublishedEvents.Should().ContainSingle(e => e is ChannelPayloadAppendedEvent);
        orderingProbe.MessageStoredAtPublishTime.Should().BeTrue(
            "consumers re-read the transcript on wake — the message row must exist before the event fires");
    }

    private sealed class AppendEventOrderingProbe(InMemoryChatMessageRepository chatRepo) : IEventPublisher
    {
        public List<IApplicationEvent> PublishedEvents { get; } = [];
        public bool? MessageStoredAtPublishTime { get; private set; }

        public async ValueTask PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default)
            where TEvent : IApplicationEvent
        {
            PublishedEvents.Add(@event);
            if (@event is ChannelPayloadAppendedEvent appended)
            {
                MessageStoredAtPublishTime = await chatRepo.GetByIdAsync(appended.PayloadId, cancellationToken) is not null;
            }
        }
    }

    [Test]
    public async Task HandleInboundAsync_TextMessage_AppendsToChannel_AndPersistsToChatMessageRepository()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var msgDto = new ChatMessageDto(
            msgId,
            channel.Id,
            _timeProvider.UtcNowUnixMs,
            "Inbound text from remote peer",
            Array.Empty<MentionDto>(),
            null,
            null,
            Array.Empty<MediaAttachmentDto>(),
            null);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.Message,
            _serializer.Serialize(msgDto),
            new byte[128]); // with padding
        var rawPayload = _serializer.Serialize(envelope);

        var context = new InboundPayloadContext(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            rawPayload,
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue(result.Error.Code + ": " + result.Error.Description);

        var record = await _chatRepo.GetByIdAsync(msgId);
        record.Should().NotBeNull();
        record!.Content.Should().Be("Inbound text from remote peer");
        record.AuthorId.Should().Be(channel.RemotePeerId);

        channel.Payloads.Should().ContainSingle(p => p.Id == msgId);
    }

    [Test]
    public async Task HandleInboundAsync_MessageWithHostileAttachmentFileNames_SanitizesOnIngest()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var attachments = new MediaAttachmentDto[]
        {
            new(new BlobId(new string('a', 64)), "CON.txt", "text/plain", 10, null, null, null, null),
            new(new BlobId(new string('b', 64)), "photo.jpg", "image/jpeg", 10, null, null, null, null),
            new(new BlobId(new string('c', 64)), "notes.txt", "text/plain", 10, null, null, null, null),
        };
        var msgDto = new ChatMessageDto(
            msgId,
            channel.Id,
            _timeProvider.UtcNowUnixMs,
            "attachments from remote peer",
            Array.Empty<MentionDto>(),
            null,
            null,
            attachments,
            null);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.Message,
            _serializer.Serialize(msgDto),
            new byte[128]);
        var rawPayload = _serializer.Serialize(envelope);

        var context = new InboundPayloadContext(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            rawPayload,
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue(result.Error.Code + ": " + result.Error.Description);
        var record = await _chatRepo.GetByIdAsync(msgId);
        record.Should().NotBeNull();
        record!.Attachments.Should().HaveCount(3);
        record.Attachments[0].FileName.Should().BeNull("reserved device names collapse to null on ingest");
        record.Attachments[1].FileName.Should().BeNull("media filenames are stripped for privacy");
        record.Attachments[2].FileName.Should().Be("notes.txt");
    }

    [Test]
    public async Task HandleInboundAsync_UnknownGroupMessage_BuffersInUnknownGroupCacheUntilJoined()
    {
        var unknownGroupId = ChannelId.New();
        var msgId = PayloadId.New();
        var msgDto = new ChatMessageDto(
            msgId,
            unknownGroupId,
            _timeProvider.UtcNowUnixMs,
            "Early group message before invite accepted",
            Array.Empty<MentionDto>(),
            null,
            null,
            Array.Empty<MediaAttachmentDto>(),
            null);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Message, _serializer.Serialize(msgDto), Array.Empty<byte>());
        var rawPayload = _serializer.Serialize(envelope);

        var context = new InboundPayloadContext(
            unknownGroupId,
            ChatTestFactory.AliceId,
            ChatTestFactory.BobId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            rawPayload,
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);
        result.IsSuccess.Should().BeTrue();

        // Buffered in unknown group cache, not yet in active chat repository
        (await _chatRepo.GetByIdAsync(msgId)).Should().BeNull();
        (await _unknownGroupCache.GetByChannelIdAsync(unknownGroupId)).Should().ContainSingle(r => r.Id == msgId);
    }

    [Test]
    public async Task HandleInboundAsync_DiscardsSteppedPaddingCleanly()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var msgDto = new ChatMessageDto(
            msgId,
            channel.Id,
            _timeProvider.UtcNowUnixMs,
            "Text with heavy padding",
            Array.Empty<MentionDto>(),
            null,
            null,
            Array.Empty<MediaAttachmentDto>(),
            null);

        var randomPadding = new byte[1024];
        new Random(42).NextBytes(randomPadding);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.Message,
            _serializer.Serialize(msgDto),
            randomPadding);
        var rawPayload = _serializer.Serialize(envelope);

        var context = new InboundPayloadContext(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            rawPayload,
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        var record = await _chatRepo.GetByIdAsync(msgId);
        record!.Content.Should().Be("Text with heavy padding");
    }

    [Test]
    public async Task HandleInboundAsync_WithMentions_ValidatesUtf8ByteBoundaries()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var text = "Hello @alice";
        var mention = MentionHelper.Create(text, 6, 6, channel.OwnerIdentityId);

        var msgId = PayloadId.New();
        var msgDto = new ChatMessageDto(
            msgId,
            channel.Id,
            _timeProvider.UtcNowUnixMs,
            text,
            new[] { mention },
            null,
            null,
            Array.Empty<MediaAttachmentDto>(),
            null);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Message, _serializer.Serialize(msgDto), Array.Empty<byte>());
        var rawPayload = _serializer.Serialize(envelope);

        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, rawPayload, _timeProvider.UtcNow);
        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        var record = await _chatRepo.GetByIdAsync(msgId);
        record!.Mentions.Should().ContainSingle();
        record.Mentions[0].StartOffset.Should().Be(6);
    }

    [Test]
    public async Task HandleInboundAsync_EmojiReaction_AppliesReactionToChatRepo()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var message = new ChatMessage(msgId, channel.Id, channel.OwnerIdentityId, _timeProvider.UtcNowUnixMs, "Original message");
        await _chatRepo.AddAsync(message);

        var reactionDto = new ReactionUpdateDto(
            msgId,
            channel.Id,
            "\u2764\ufe0f",
            ReactionAction.Add,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Reaction, _serializer.Serialize(reactionDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        var updated = await _chatRepo.GetByIdAsync(msgId);
        updated!.Reactions.Should().ContainSingle(r => r.Emoji.Value == "\u2764\ufe0f" && r.ReactorId == channel.RemotePeerId);
    }

    [Test]
    public async Task HandleInboundAsync_InvalidEmoji_ReturnsInvalidEmoji()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var message = new ChatMessage(msgId, channel.Id, channel.OwnerIdentityId, _timeProvider.UtcNowUnixMs, "Original message");
        await _chatRepo.AddAsync(message);

        var reactionDto = new ReactionUpdateDto(
            msgId,
            channel.Id,
            "NOT_AN_EMOJI_AND_TOO_LONG",
            ReactionAction.Add,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Reaction, _serializer.Serialize(reactionDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_EMOJI");
    }

    [Test]
    public async Task HandleInboundAsync_MessageEdit_WithinWindow_UpdatesChatRepo()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var initialSentMs = _timeProvider.UtcNowUnixMs;
        var message = new ChatMessage(msgId, channel.Id, channel.RemotePeerId, initialSentMs, "Initial");
        await _chatRepo.AddAsync(message);

        _timeProvider.Advance(TimeSpan.FromHours(1));

        var editDto = new MessageEditDto(
            msgId,
            channel.Id,
            "Edited remote text",
            Array.Empty<MentionDto>(),
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Edit, _serializer.Serialize(editDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        var updated = await _chatRepo.GetByIdAsync(msgId);
        updated!.Content.Should().Be("Edited remote text");
        updated.EditedAtUnixMs.Should().Be(_timeProvider.UtcNowUnixMs);
    }

    [Test]
    public async Task HandleInboundAsync_MessageEdit_WhenSenderSpoofsTimestampPast24HourReceiverWindow_RejectsEdit()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var initialSentMs = _timeProvider.UtcNowUnixMs;
        var message = new ChatMessage(msgId, channel.Id, channel.RemotePeerId, initialSentMs, "Initial");
        await _chatRepo.AddAsync(message);

        // Receiver clock is now 30 hours later, but sender spoofs EditedAtUnixMs = initialSentMs + 1000
        _timeProvider.Advance(TimeSpan.FromHours(30));

        var spoofedEditDto = new MessageEditDto(
            msgId,
            channel.Id,
            "Spoofed backdated edit",
            Array.Empty<MentionDto>(),
            initialSentMs + 1000);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Edit, _serializer.Serialize(spoofedEditDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("EDIT_WINDOW_EXPIRED");
    }

    [Test]
    public async Task HandleInboundAsync_MessageEdit_NonAuthor_RejectsEdit()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var message = new ChatMessage(msgId, channel.Id, channel.OwnerIdentityId, _timeProvider.UtcNowUnixMs, "Owner text");
        await _chatRepo.AddAsync(message);

        var editDto = new MessageEditDto(
            msgId,
            channel.Id,
            "Attempted hijack",
            Array.Empty<MentionDto>(),
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Edit, _serializer.Serialize(editDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_AUTHOR");
    }

    [Test]
    public async Task HandleInboundAsync_MessageTombstone_ReplacesWithDeletedPlaceholder()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var message = new ChatMessage(msgId, channel.Id, channel.RemotePeerId, _timeProvider.UtcNowUnixMs, "Sensitive text");
        await _chatRepo.AddAsync(message);

        var tombstoneDto = new MessageTombstoneDto(
            msgId,
            channel.Id,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Tombstone, _serializer.Serialize(tombstoneDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        var updated = await _chatRepo.GetByIdAsync(msgId);
        updated!.IsTombstone.Should().BeTrue();
        updated.Content.Should().Be("This message was deleted");
    }

    [Test]
    public async Task HandleInboundAsync_ReadReceipt_PreservesReceiptBasedExpiration()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var originalExpiry = _timeProvider.UtcNowUnixMs + 30_000UL;
        var message = new ChatMessage(
            msgId,
            channel.Id,
            channel.OwnerIdentityId,
            _timeProvider.UtcNowUnixMs,
            "Ephemeral 1:1 message",
            expiresAtUnixMs: originalExpiry);
        await _chatRepo.AddAsync(message);

        _timeProvider.Advance(TimeSpan.FromMinutes(2));

        // Valid read receipt marks the message read but must not restart receipt-based expiration.
        var validReceipt = new ReadReceiptDto(channel.Id, msgId, _timeProvider.UtcNowUnixMs);
        var validEnv = new ChatPayloadEnvelopeDto(ChatPayloadType.ReadReceipt, _serializer.Serialize(validReceipt), Array.Empty<byte>());
        var validCtx = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(validEnv), _timeProvider.UtcNow);
        var validResult = await _sut.HandleInboundAsync(validCtx);
        validResult.IsSuccess.Should().BeTrue();

        var updated = await _chatRepo.GetByIdAsync(msgId);
        updated!.ReadAtUnixMs.Should().Be(_timeProvider.UtcNowUnixMs);
        updated.ExpiresAtUnixMs.Should().Be(originalExpiry);
    }

    [Test]
    public async Task HandleInboundAsync_ExpirationTimerUpdate_UsesReceiptBasedNonRetroactiveExpiry_AndRejectsStaleUpdate()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        async ValueTask<DomainResult> DispatchTimerUpdate(uint? timerSeconds, ulong timestampUnixMs)
        {
            var updateDto = new ExpirationTimerUpdateDto(channel.Id, timerSeconds, timestampUnixMs);
            var envelope = new ChatPayloadEnvelopeDto(
                ChatPayloadType.ExpirationTimerUpdate,
                _serializer.Serialize(updateDto),
                Array.Empty<byte>());
            var context = new InboundPayloadContext(
                channel.Id,
                channel.OwnerIdentityId,
                channel.RemotePeerId,
                ChatTestFactory.BobDeviceId,
                AppId.Chat,
                _serializer.Serialize(envelope),
                _timeProvider.UtcNow);
            return await _sut.HandleInboundAsync(context);
        }

        async ValueTask<ulong?> DispatchMessageAndGetExpiry()
        {
            var msgId = PayloadId.New();
            var msgDto = new ChatMessageDto(
                msgId,
                channel.Id,
                _timeProvider.UtcNowUnixMs,
                "disappearing message",
                Array.Empty<MentionDto>(),
                null,
                null,
                Array.Empty<MediaAttachmentDto>(),
                null);
            var envelope = new ChatPayloadEnvelopeDto(
                ChatPayloadType.Message,
                _serializer.Serialize(msgDto),
                Array.Empty<byte>());
            var context = new InboundPayloadContext(
                channel.Id,
                channel.OwnerIdentityId,
                channel.RemotePeerId,
                ChatTestFactory.BobDeviceId,
                AppId.Chat,
                _serializer.Serialize(envelope),
                _timeProvider.UtcNow);

            var result = await _sut.HandleInboundAsync(context);
            result.IsSuccess.Should().BeTrue(result.Error.Code + ": " + result.Error.Description);
            return (await _chatRepo.GetByIdAsync(msgId))!.ExpiresAtUnixMs;
        }

        var initialTimestamp = _timeProvider.UtcNowUnixMs;
        (await DispatchTimerUpdate(30u, initialTimestamp)).IsSuccess.Should().BeTrue();
        (await _channelRepo.GetDirectByIdAsync(channel.Id))!.DisappearingMessageTimerSeconds.Should().Be(30u);

        var firstMessageExpiry = await DispatchMessageAndGetExpiry();
        firstMessageExpiry.Should().Be(initialTimestamp + 30_000UL);

        _timeProvider.Advance(TimeSpan.FromSeconds(1));
        var newerTimestamp = _timeProvider.UtcNowUnixMs;
        (await DispatchTimerUpdate(60u, newerTimestamp)).IsSuccess.Should().BeTrue();
        (await _channelRepo.GetDirectByIdAsync(channel.Id))!.DisappearingMessageTimerSeconds.Should().Be(60u);

        var secondMessageExpiry = await DispatchMessageAndGetExpiry();
        secondMessageExpiry.Should().Be(newerTimestamp + 60_000UL);
        firstMessageExpiry.Should().Be(initialTimestamp + 30_000UL);

        var staleTimestamp = initialTimestamp + 500UL;
        (await DispatchTimerUpdate(5u, staleTimestamp)).IsSuccess.Should().BeTrue();
        (await _channelRepo.GetDirectByIdAsync(channel.Id))!.DisappearingMessageTimerSeconds.Should().Be(60u);
    }

    [Test]
    public async Task HandleInboundAsync_InvalidExpirationTimerUpdate_DoesNotPoisonLwwState()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        async ValueTask<DomainResult> DispatchTimerUpdate(uint? timerSeconds, ulong timestampUnixMs)
        {
            var updateDto = new ExpirationTimerUpdateDto(channel.Id, timerSeconds, timestampUnixMs);
            var envelope = new ChatPayloadEnvelopeDto(
                ChatPayloadType.ExpirationTimerUpdate,
                _serializer.Serialize(updateDto),
                Array.Empty<byte>());
            var context = new InboundPayloadContext(
                channel.Id,
                channel.OwnerIdentityId,
                channel.RemotePeerId,
                ChatTestFactory.BobDeviceId,
                AppId.Chat,
                _serializer.Serialize(envelope),
                _timeProvider.UtcNow);
            return await _sut.HandleInboundAsync(context);
        }

        var invalidResult = await DispatchTimerUpdate(999_999_999u, ulong.MaxValue);

        invalidResult.IsFailure.Should().BeTrue();
        invalidResult.Error.Code.Should().Be("INVALID_DISAPPEARING_TIMER");
        (await _channelRepo.GetDirectByIdAsync(channel.Id))!.DisappearingMessageTimerSeconds.Should().BeNull();

        var validTimestamp = _timeProvider.UtcNowUnixMs;
        var validResult = await DispatchTimerUpdate(30u, validTimestamp);

        validResult.IsSuccess.Should().BeTrue(validResult.Error.Description);
        (await _channelRepo.GetDirectByIdAsync(channel.Id))!.DisappearingMessageTimerSeconds.Should().Be(30u,
            "the invalid future-dated update must not reserve its timestamp in LWW state");
    }

    [Test]
    public async Task HandleInboundAsync_ExpirationTimerUpdate_SameChannelDifferentLocalOwners_DoesNotSuppressRemotePersona()
    {
        var channelId = ChannelId.New();
        var aliceChannel = ChatTestFactory.CreateDirectChannel(
            _timeProvider,
            channelId,
            ownerId: ChatTestFactory.AliceId,
            peerId: ChatTestFactory.BobId);
        var bobChannel = ChatTestFactory.CreateDirectChannel(
            _timeProvider,
            channelId,
            ownerId: ChatTestFactory.BobId,
            peerId: ChatTestFactory.AliceId);

        var aliceChannelRepo = new InMemoryChannelRepository();
        await aliceChannelRepo.SaveDirectAsync(aliceChannel);
        var aliceService = new ChatService(
            new InMemoryChatMessageRepository(),
            aliceChannelRepo,
            new TestPayloadSender(),
            _serializer,
            _timeProvider,
            new FakeBlobStorageService(),
            new InMemoryPeerIntroductionConsentRepository(),
            new FakePeerInvitationService(),
            new InMemoryPeerContactRepository(),
            new FakePeerConnectionService(),
            new RecordingEventPublisher());

        var bobChannelRepo = new InMemoryChannelRepository();
        await bobChannelRepo.SaveDirectAsync(bobChannel);
        var bobHandler = new ChatPayloadHandler(
            new InMemoryChatMessageRepository(),
            bobChannelRepo,
            new InMemoryGroupInvitationRepository(),
            _serializer,
            _timeProvider,
            new TestPayloadSender(),
            new InMemoryUnknownGroupCache(),
            blobStorage: new FakeBlobStorageService(),
            new InMemoryPeerProfileRepository(),
            new FakeProfileDeliveryClient(),
            new FakeProfileManager(),
            new ChatTestCryptoEngine(),
            new FakePeerMailboxRoutingRepository(),
            new RecordingEventPublisher(),
            new InMemoryPeerIntroductionConsentRepository(),
            new InMemoryPeerContactRepository(),
            new FakeGroupLifecycleService(),
            new FakeRelayDirectory(),
            ConfirmerFactory.Create(bobChannelRepo),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ChatPayloadHandler>.Instance);

        var localResult = await aliceService.SetDisappearingTimerAsync(channelId, 30u);
        localResult.IsSuccess.Should().BeTrue(localResult.Error.Description);
        var timestamp = _timeProvider.UtcNowUnixMs;

        var updateDto = new ExpirationTimerUpdateDto(channelId, 30u, timestamp);
        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.ExpirationTimerUpdate,
            _serializer.Serialize(updateDto),
            Array.Empty<byte>());
        var bobContext = new InboundPayloadContext(
            channelId,
            bobChannel.OwnerIdentityId,
            bobChannel.RemotePeerId,
            ChatTestFactory.AliceDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var inboundResult = await bobHandler.HandleInboundAsync(bobContext);

        inboundResult.IsSuccess.Should().BeTrue(inboundResult.Error.Description);
        (await bobChannelRepo.GetDirectByIdAsync(channelId))!.DisappearingMessageTimerSeconds.Should().Be(30u,
            "Alice's local write must be scoped to Alice and must not suppress the same update received by Bob's persona");
    }

    [Test]
    public void ChatIngressFilter_RejectsOversizedFramesAndRateLimitsFloods()
    {
        var filter = new ChatIngressFilter(_timeProvider, maxFramesPerWindow: 2);
        var channelId = ChannelId.New();

        // 1. Oversized frame (> 64 KB) is dropped before deserialization
        var oversized = new InboundPayloadContext(
            channelId,
            ChatTestFactory.AliceId,
            ChatTestFactory.BobId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            new byte[ChatIngressFilter.MaxWireFrameBytes + 1],
            _timeProvider.UtcNow);
        filter.Evaluate(oversized).Should().Be(IngressDecision.DiscardSilently);

        // 2. Valid frames accepted up to rate limit
        var validFrame = new InboundPayloadContext(
            channelId,
            ChatTestFactory.AliceId,
            ChatTestFactory.BobId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            new byte[256],
            _timeProvider.UtcNow);
        filter.Evaluate(validFrame).Should().Be(IngressDecision.Accept);
        filter.Evaluate(validFrame).Should().Be(IngressDecision.Accept);
        filter.Evaluate(validFrame).Should().Be(IngressDecision.DiscardSilently);
    }

    [Test]
    public async Task HandleInboundAsync_CorruptedEnvelope_ReturnsDeserializationError()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        var garbage = new byte[] { 0xFF, 0xFE, 0x00, 0x01 };

        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, garbage, _timeProvider.UtcNow);
        var result = await _sut.HandleInboundAsync(context);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("DESERIALIZATION_FAILED");
    }

    [Test]
    public async Task HandleInboundAsync_FutureUnknownType_ReturnsSuccessWithoutError()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        var unknownType = (ChatPayloadType)99;

        var envelope = new ChatPayloadEnvelopeDto(unknownType, new byte[] { 1, 2, 3 }, Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
    }

    [Test]
    public async Task HandleInboundAsync_GroupReadReceipt_MarksOnlyLocalOwnersOutgoingMessages()
    {
        var carol = PublicIdentityId.New();
        var group = ChatTestFactory.CreateGroupChannel(
            _timeProvider,
            creatorId: ChatTestFactory.AliceId,
            activeMembers: new[] { ChatTestFactory.BobId, carol });
        await _channelRepo.SaveGroupAsync(group);

        // Alice (local persona) authored two; Carol authored two interleaved.
        var alice1 = new ChatMessage(PayloadId.New(), group.Id, ChatTestFactory.AliceId, 1000UL, "mine 1",
            receivedAtUnixMs: 1000UL);
        var carol1 = new ChatMessage(PayloadId.New(), group.Id, carol, 1100UL, "carol 1",
            receivedAtUnixMs: 1100UL);
        var alice2 = new ChatMessage(PayloadId.New(), group.Id, ChatTestFactory.AliceId, 1200UL, "mine 2 (upTo)",
            receivedAtUnixMs: 1200UL);
        var carol2 = new ChatMessage(PayloadId.New(), group.Id, carol, 1300UL, "carol 2",
            receivedAtUnixMs: 1300UL);

        await _chatRepo.AddAsync(alice1);
        await _chatRepo.AddAsync(carol1);
        await _chatRepo.AddAsync(alice2);
        await _chatRepo.AddAsync(carol2);

        var receipt = new ReadReceiptDto(group.Id, alice2.Id, _timeProvider.UtcNowUnixMs);
        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.ReadReceipt, _serializer.Serialize(receipt), Array.Empty<byte>());
        var context = new InboundPayloadContext(
            group.Id,
            ChatTestFactory.AliceId,   // local recipient persona
            ChatTestFactory.BobId,     // receipt sent by Bob
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue(result.Error.Code + ": " + result.Error.Description);
        (await _chatRepo.GetByIdAsync(alice1.Id))!.ReadAtUnixMs.Should().NotBeNull(
            "scalar 'read by at least one member' marks our earlier outgoing messages");
        (await _chatRepo.GetByIdAsync(alice2.Id))!.ReadAtUnixMs.Should().NotBeNull();
        (await _chatRepo.GetByIdAsync(carol1.Id))!.ReadAtUnixMs.Should().BeNull(
            "Bob's receipt must not mark Carol's messages read");
        (await _chatRepo.GetByIdAsync(carol2.Id))!.ReadAtUnixMs.Should().BeNull();
    }

    [Test]
    public async Task HandleInboundAsync_DirectReadReceipt_MarksLocalOwnersMessagesOnly()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var mine = new ChatMessage(PayloadId.New(), channel.Id, channel.OwnerIdentityId, 1000UL, "outgoing",
            receivedAtUnixMs: 1000UL);
        var theirs = new ChatMessage(PayloadId.New(), channel.Id, channel.RemotePeerId, 1100UL, "incoming",
            receivedAtUnixMs: 1100UL);
        var mineUpTo = new ChatMessage(PayloadId.New(), channel.Id, channel.OwnerIdentityId, 1200UL, "outgoing upTo",
            receivedAtUnixMs: 1200UL);

        await _chatRepo.AddAsync(mine);
        await _chatRepo.AddAsync(theirs);
        await _chatRepo.AddAsync(mineUpTo);

        var receipt = new ReadReceiptDto(channel.Id, mineUpTo.Id, _timeProvider.UtcNowUnixMs);
        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.ReadReceipt, _serializer.Serialize(receipt), Array.Empty<byte>());
        var context = new InboundPayloadContext(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        (await _chatRepo.GetByIdAsync(mine.Id))!.ReadAtUnixMs.Should().NotBeNull();
        (await _chatRepo.GetByIdAsync(mineUpTo.Id))!.ReadAtUnixMs.Should().NotBeNull();
        (await _chatRepo.GetByIdAsync(theirs.Id))!.ReadAtUnixMs.Should().BeNull(
            "the peer's own messages are never marked by their receipt");
    }

    [Test]
    public async Task HandleInboundAsync_GroupDeliveryReceipt_MarksOnlyLocalOwnersOutgoingMessages()
    {
        var carol = PublicIdentityId.New();
        var group = ChatTestFactory.CreateGroupChannel(
            _timeProvider,
            creatorId: ChatTestFactory.AliceId,
            activeMembers: new[] { ChatTestFactory.BobId, carol });
        await _channelRepo.SaveGroupAsync(group);

        var mine = new ChatMessage(PayloadId.New(), group.Id, ChatTestFactory.AliceId, 1000UL, "mine",
            receivedAtUnixMs: 1000UL);
        var carols = new ChatMessage(PayloadId.New(), group.Id, carol, 1100UL, "carol's",
            receivedAtUnixMs: 1100UL);

        await _chatRepo.AddAsync(mine);
        await _chatRepo.AddAsync(carols);

        var receipt = new DeliveryReceiptDto(group.Id, carols.Id, _timeProvider.UtcNowUnixMs);
        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.DeliveryReceipt, _serializer.Serialize(receipt), Array.Empty<byte>());
        var context = new InboundPayloadContext(
            group.Id,
            ChatTestFactory.AliceId,
            ChatTestFactory.BobId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue(result.Error.Code + ": " + result.Error.Description);
        (await _chatRepo.GetByIdAsync(mine.Id))!.DeliveredAtUnixMs.Should().NotBeNull(
            "our earlier outgoing messages are marked delivered");
        (await _chatRepo.GetByIdAsync(carols.Id))!.DeliveredAtUnixMs.Should().BeNull(
            "other members' messages are never marked by a peer receipt");
    }

    [Test]
    public async Task HandleInboundAsync_ExpirationTimerUpdate_PublishesTimerChangedEvent()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var updateDto = new ExpirationTimerUpdateDto(channel.Id, 45u, _timeProvider.UtcNowUnixMs);
        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.ExpirationTimerUpdate, _serializer.Serialize(updateDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue(result.Error.Code + ": " + result.Error.Description);
        (await _channelRepo.GetDirectByIdAsync(channel.Id))!.DisappearingMessageTimerSeconds.Should().Be(45u);
        _eventPublisher.PublishedEvents.OfType<ChannelDisappearingTimerChangedEvent>()
            .Should().ContainSingle(e =>
                e.ChannelId == channel.Id &&
                e.TimerSeconds == 45u &&
                e.OwnerIdentityId == channel.OwnerIdentityId &&
                e.SenderIdentityId == channel.RemotePeerId);
    }

    #region Profile Capability Tests

    [Test]
    public async Task HandleInboundAsync_ProfileCapability_AuthorDerivedFromContext_Succeeds()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);

        var fakePackage = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _profileDeliveryClient.HostedProfiles[locator] = fakePackage;
        _profileManager.OnDecryptProfile = (pkg, key, engine, rev) =>
            DomainResult<ProfileMetadata>.Success(new ProfileMetadata("Bob Context", null, null, 1));

        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value!;
        _relayDirectory.SeedLink(relayEndpoint, channel.OwnerIdentityId);

        var dto = new ProfileCapabilityDto(
            channel.Id,
            channel.RemotePeerId,
            profileKey.ToArray(),
            locator.ToArray(),
            Revision: 1,
            _timeProvider.UtcNowUnixMs,
            SourceEndpoint: relayEndpoint.Value);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.ProfileCapability, _serializer.Serialize(dto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        // Sender identity is derived from the authenticated context, not the DTO: the
        // capability is attributed to Bob (the cryptographic sender) and ingestion succeeds.
        result.IsSuccess.Should().BeTrue();
        var persisted = await _peerProfileRepo.GetByPeerIdAsync(channel.OwnerIdentityId, channel.RemotePeerId);
        persisted.Should().NotBeNull();
        persisted!.DisplayName.Should().Be("Bob Context");
    }

    [Test]
    public async Task HandleInboundAsync_ProfileCapability_ChannelMismatch_ReturnsChannelMismatch()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);

        var dto = new ProfileCapabilityDto(
            ChannelId.New(), // Mismatching channel
            channel.RemotePeerId,
            profileKey.ToArray(),
            locator.ToArray(),
            Revision: 1,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.ProfileCapability, _serializer.Serialize(dto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CHANNEL_MISMATCH");
    }

    [Test]
    public async Task HandleInboundAsync_ProfileCapability_CachedRevisionEqualOrGreater_SkipsFetch()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        // Seed repository with revision 2
        var existing = new PeerProfileRecord(
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            "Bob",
            "Current bio",
            null,
            Revision: 2,
            _timeProvider.UtcNow);
        await _peerProfileRepo.SaveAsync(existing);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);

        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value!;
        _relayDirectory.SeedLink(relayEndpoint, channel.OwnerIdentityId);

        // Inbound DTO advertises revision 2 (same as cached)
        var dto = new ProfileCapabilityDto(
            channel.Id,
            channel.RemotePeerId,
            profileKey.ToArray(),
            locator.ToArray(),
            Revision: 2,
            _timeProvider.UtcNowUnixMs,
            SourceEndpoint: relayEndpoint.Value);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.ProfileCapability, _serializer.Serialize(dto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        _profileDeliveryClient.FetchCallCount.Should().Be(0);
    }

    [Test]
    public async Task HandleInboundAsync_ProfileCapability_NewerRevision_FetchesDecryptsAndPersistsProfile()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);

        // Host ciphertext in delivery client
        var fakePackage = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _profileDeliveryClient.HostedProfiles[locator] = fakePackage;
        _profileDeliveryClient.HostedRevisions[locator] = 5;

        _profileManager.OnDecryptProfile = (pkg, key, engine, rev) =>
            DomainResult<ProfileMetadata>.Success(new ProfileMetadata("Bob Updated", null, "New status bio", rev ?? 5));

        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value!;
        _relayDirectory.SeedLink(relayEndpoint, channel.OwnerIdentityId);

        var dto = new ProfileCapabilityDto(
            channel.Id,
            channel.RemotePeerId,
            profileKey.ToArray(),
            locator.ToArray(),
            Revision: 5,
            _timeProvider.UtcNowUnixMs,
            SourceEndpoint: relayEndpoint.Value);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.ProfileCapability, _serializer.Serialize(dto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        _profileDeliveryClient.FetchCallCount.Should().Be(1);

        var persisted = await _peerProfileRepo.GetByPeerIdAsync(channel.OwnerIdentityId, channel.RemotePeerId);
        persisted.Should().NotBeNull();
        persisted!.DisplayName.Should().Be("Bob Updated");
        persisted.StatusBio.Should().Be("New status bio");
        persisted.Revision.Should().Be(5);
    }

    [Test]
    public async Task HandleInboundAsync_ProfileCapability_TrustedAvatarEndpoint_DownloadsBlob()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);

        _profileDeliveryClient.HostedProfiles[locator] = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _profileDeliveryClient.HostedRevisions[locator] = 5;

        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value!;
        _relayDirectory.SeedLink(relayEndpoint, channel.OwnerIdentityId);

        var avatarRef = AvatarReference(relayEndpoint.Value);
        _profileManager.OnDecryptProfile = (pkg, key, engine, rev) =>
            DomainResult<ProfileMetadata>.Success(
                new ProfileMetadata("Bob", null, null, rev ?? 5, avatarRef));

        var dto = new ProfileCapabilityDto(
            channel.Id,
            channel.RemotePeerId,
            profileKey.ToArray(),
            locator.ToArray(),
            Revision: 5,
            _timeProvider.UtcNowUnixMs,
            SourceEndpoint: relayEndpoint.Value);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.ProfileCapability, _serializer.Serialize(dto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        _blobStorage.DownloadCallCount.Should().Be(1);
    }

    [Test]
    public async Task HandleInboundAsync_ProfileCapability_UntrustedAvatarEndpoint_SkipsDownloadButIngests()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);

        _profileDeliveryClient.HostedProfiles[locator] = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _profileDeliveryClient.HostedRevisions[locator] = 5;

        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value!;
        _relayDirectory.SeedLink(relayEndpoint, channel.OwnerIdentityId);

        var avatarRef = AvatarReference("percolator://untrusted.example.com");
        _profileManager.OnDecryptProfile = (pkg, key, engine, rev) =>
            DomainResult<ProfileMetadata>.Success(
                new ProfileMetadata("Bob", null, null, rev ?? 5, avatarRef));

        var dto = new ProfileCapabilityDto(
            channel.Id,
            channel.RemotePeerId,
            profileKey.ToArray(),
            locator.ToArray(),
            Revision: 5,
            _timeProvider.UtcNowUnixMs,
            SourceEndpoint: relayEndpoint.Value);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.ProfileCapability, _serializer.Serialize(dto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        _blobStorage.DownloadCallCount.Should().Be(0);

        var persisted = await _peerProfileRepo.GetByPeerIdAsync(channel.OwnerIdentityId, channel.RemotePeerId);
        persisted.Should().NotBeNull();
        persisted!.AvatarReference.Should().NotBeNull();
    }

    private static BlobReference AvatarReference(string relayEndpointUri) => new()
    {
        Id = new BlobId(Guid.NewGuid().ToString("N")),
        CiphertextSha256 = new byte[32],
        EncryptionKey = new byte[32],
        BaseNonce = new byte[12],
        PlaintextSizeBytes = 64,
        CiphertextSizeBytes = 80,
        MimeType = "image/png",
        ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(7),
        StorageMode = BlobStorageMode.PublicRelayBlob,
        RelayEndpointUri = relayEndpointUri
    };

    [Test]
    public async Task HandleInboundAsync_ProfileCapability_HostedRevisionRollback_SkipsOverwrite()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);

        _profileDeliveryClient.HostedProfiles[locator] = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _profileDeliveryClient.HostedRevisions[locator] = 3; // < dto.Revision (5)

        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value!;
        _relayDirectory.SeedLink(relayEndpoint, channel.OwnerIdentityId);

        var dto = new ProfileCapabilityDto(
            channel.Id,
            channel.RemotePeerId,
            profileKey.ToArray(),
            locator.ToArray(),
            Revision: 5,
            _timeProvider.UtcNowUnixMs,
            SourceEndpoint: relayEndpoint.Value);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.ProfileCapability, _serializer.Serialize(dto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        (await _peerProfileRepo.GetByPeerIdAsync(channel.OwnerIdentityId, channel.RemotePeerId)).Should().BeNull();
    }

    [Test]
    public async Task HandleInboundAsync_ProfileCapability_DecryptionFailure_ReturnsFailure()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);

        var fakePackage = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _profileDeliveryClient.HostedProfiles[locator] = fakePackage;

        _profileManager.OnDecryptProfile = (pkg, key, engine, rev) =>
            DomainResult<ProfileMetadata>.Failure(new DomainError("DECRYPTION_FAILED", "Authentication tag mismatch"));

        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value!;
        _relayDirectory.SeedLink(relayEndpoint, channel.OwnerIdentityId);

        var dto = new ProfileCapabilityDto(
            channel.Id,
            channel.RemotePeerId,
            profileKey.ToArray(),
            locator.ToArray(),
            Revision: 1,
            _timeProvider.UtcNowUnixMs,
            SourceEndpoint: relayEndpoint.Value);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.ProfileCapability, _serializer.Serialize(dto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("DECRYPTION_FAILED");
    }

    [Test]
    public async Task HandleInboundAsync_ProfileCapability_Relay_RegistersRelayEndpoint()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);
        var authorKey = IdentityKey.FromSpan(new byte[32]);
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value!;
        _relayDirectory.SeedLink(relayEndpoint, channel.OwnerIdentityId);

        var fakePackage = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _profileDeliveryClient.HostedProfiles[locator] = fakePackage;
        _profileManager.OnDecryptProfile = (pkg, key, engine, rev) =>
            DomainResult<ProfileMetadata>.Success(new ProfileMetadata("Bob Relay", null, null, 1));

        var dto = new ProfileCapabilityDto(
            channel.Id,
            channel.RemotePeerId,
            profileKey.ToArray(),
            locator.ToArray(),
            Revision: 1,
            _timeProvider.UtcNowUnixMs,
            authorKey.Span.ToArray(),
            SourceEndpoint: "percolator://relay.example.com",
            SourceType: ProfileSourceType.Relay);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.ProfileCapability, _serializer.Serialize(dto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        var updatedChannel = await _channelRepo.GetDirectByIdAsync(channel.Id);
        updatedChannel!.RelayEndpoint.Should().Be(RelayEndpoint.Create("percolator://relay.example.com").Value);

        var savedRoute = await _peerMailboxRoutingRepo.GetByPeerIdAsync(channel.OwnerIdentityId, channel.RemotePeerId);
        savedRoute.Should().NotBeNull();
        savedRoute!.LocalOwnerIdentityId.Should().Be(channel.OwnerIdentityId);
        savedRoute.PeerIdentityId.Should().Be(channel.RemotePeerId);
        savedRoute.RelayEndpoint.Should().Be(RelayEndpoint.Create("percolator://relay.example.com").Value);
    }

    [Test]
    public async Task HandleInboundAsync_ProfileCapability_RelayLinkedOnlyByAnotherPersona_DoesNotPersistRoutingCapability()
    {
        // The relay endpoint is linked only by Persona B in the same vault; the capability is
        // delivered to Persona A. Matching must consult Persona A's links only — zero
        // cross-persona capability persistence.
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);
        var authorKey = IdentityKey.FromSpan(new byte[32]);
        var relayEndpoint = RelayEndpoint.Create("percolator://relay.example.com").Value!;
        var otherPersonaId = PublicIdentityId.New();
        _relayDirectory.SeedLink(relayEndpoint, otherPersonaId);

        var dto = new ProfileCapabilityDto(
            channel.Id,
            channel.RemotePeerId,
            profileKey.ToArray(),
            locator.ToArray(),
            Revision: 1,
            _timeProvider.UtcNowUnixMs,
            authorKey.Span.ToArray(),
            SourceEndpoint: "percolator://relay.example.com",
            SourceType: ProfileSourceType.Relay);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.ProfileCapability, _serializer.Serialize(dto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        var savedRoute = await _peerMailboxRoutingRepo.GetByPeerIdAsync(channel.OwnerIdentityId, channel.RemotePeerId);
        savedRoute.Should().BeNull();
    }

    [Test]
    public async Task HandleInboundAsync_ProfileCapability_WithoutSourceEndpoint_DoesNotUpdateChannelRelayEndpoint()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider, anchorRelay: false);
        await _channelRepo.SaveDirectAsync(channel);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);

        var fakePackage = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _profileDeliveryClient.HostedProfiles[locator] = fakePackage;
        _profileManager.OnDecryptProfile = (pkg, key, engine, rev) =>
            DomainResult<ProfileMetadata>.Success(new ProfileMetadata("Bob Relay", null, null, 1));

        var dto = new ProfileCapabilityDto(
            channel.Id,
            channel.RemotePeerId,
            profileKey.ToArray(),
            locator.ToArray(),
            Revision: 1,
            _timeProvider.UtcNowUnixMs,
            AuthorPublicKeyBytes: null,
            SourceEndpoint: null,
            SourceType: ProfileSourceType.Relay);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.ProfileCapability, _serializer.Serialize(dto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        var updatedChannel = await _channelRepo.GetDirectByIdAsync(channel.Id);
        updatedChannel!.RelayEndpoint.Should().BeNull();
    }

    #endregion

    #region Security Tests (Step 2.3)

    [Test]
    public async Task HandleInboundAsync_ForgedReactionAuthor_ReactionAttributedToAuthenticatedSender()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var message = new ChatMessage(msgId, channel.Id, channel.OwnerIdentityId, _timeProvider.UtcNowUnixMs, "Original message");
        await _chatRepo.AddAsync(message);

        // Reaction is attributed to the authenticated sender (Bob), not a DTO-claimed author
        var forgedReactionDto = new ReactionUpdateDto(
            msgId,
            channel.Id,
            "\ud83d\udc4d",
            ReactionAction.Add,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Reaction, _serializer.Serialize(forgedReactionDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        // The reaction is attributed to the authenticated sender (Bob); no DTO-claimed
        // author exists to forge, so ingestion succeeds.
        result.IsSuccess.Should().BeTrue();
        var updated = await _chatRepo.GetByIdAsync(msgId);
        updated!.Reactions.Should().ContainSingle(r => r.ReactorId == channel.RemotePeerId);
    }

    [Test]
    public async Task HandleInboundAsync_CrossChannelPayload_ReturnsChannelMismatch()
    {
        var channelA = ChatTestFactory.CreateDirectChannel(_timeProvider);
        var channelB = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channelA);
        await _channelRepo.SaveDirectAsync(channelB);

        var msgId = PayloadId.New();
        // Message is in channelA
        var message = new ChatMessage(msgId, channelA.Id, channelA.RemotePeerId, _timeProvider.UtcNowUnixMs, "Original message");
        await _chatRepo.AddAsync(message);

        // Reaction specifies channelB, delivered over channelB context
        var crossChannelReaction = new ReactionUpdateDto(
            msgId,
            channelB.Id,
            "\ud83d\udc4d",
            ReactionAction.Add,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Reaction, _serializer.Serialize(crossChannelReaction), Array.Empty<byte>());
        var context = new InboundPayloadContext(channelB.Id, channelB.OwnerIdentityId, channelA.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CHANNEL_MISMATCH");
    }

    [Test]
    public async Task HandleInboundAsync_ReplayedMessage_DoesNotOverwriteTombstone()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var message = new ChatMessage(msgId, channel.Id, channel.RemotePeerId, _timeProvider.UtcNowUnixMs, "Secret message");
        message.ApplyTombstone(channel.RemotePeerId, _timeProvider.UtcNowUnixMs + 500);
        await _chatRepo.AddAsync(message);

        // Attacker replays initial message DTO
        var replayDto = new ChatMessageDto(
            msgId,
            channel.Id,
            _timeProvider.UtcNowUnixMs,
            "Secret message resurrected",
            Array.Empty<MentionDto>(),
            null,
            null,
            Array.Empty<MediaAttachmentDto>(),
            null);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Message, _serializer.Serialize(replayDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue(); // Idempotently accepted
        var stored = await _chatRepo.GetByIdAsync(msgId);
        stored!.IsTombstone.Should().BeTrue();
        stored.Content.Should().Be("This message was deleted"); // Not overwritten!
    }

    [Test]
    public async Task HandleInboundAsync_GroupInvitation_AttributesInviterToAuthenticatedSender()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        // The invitation carries no self-asserted inviter: the pending record is attributed
        // to the authenticated sender (Bob) from the inbound context.
        var invite = new GroupInvitationDto(
            new InvitationId("invite-999"),
            ChannelId.New(),
            "Team Group",
            null,
            _timeProvider.UtcNowUnixMs + 3600_000,
            IdentityKey.FromBytes(RandomNumberGenerator.GetBytes(32)));

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.GroupInvitation, _serializer.Serialize(invite), Array.Empty<byte>());
        var context = new InboundPayloadContext(channel.Id, channel.OwnerIdentityId, channel.RemotePeerId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        var stored = await _invitationRepo.GetByIdAsync(channel.OwnerIdentityId, new InvitationId("invite-999"));
        stored.Should().NotBeNull();
        stored!.InviterId.Should().Be(channel.RemotePeerId);
    }

    [Test]
    public async Task HandleInboundAsync_GroupAdminTombstone_WhenAdmin_SucceedsWithAdminPlaceholder()
    {
        var authorId = PublicIdentityId.New();
        var group = ChatTestFactory.CreateGroupChannel(_timeProvider, activeMembers: new[] { authorId });
        var adminId = group.Members.First().Id;
        await _channelRepo.SaveGroupAsync(group);

        var msgId = PayloadId.New();
        var message = new ChatMessage(msgId, group.Id, authorId, _timeProvider.UtcNowUnixMs, "Abusive text");
        await _chatRepo.AddAsync(message);

        // Admin (group creator) sends tombstone
        var tombstoneDto = new MessageTombstoneDto(
            msgId,
            group.Id,
            _timeProvider.UtcNowUnixMs + 100);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Tombstone, _serializer.Serialize(tombstoneDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(group.Id, adminId, adminId, ChatTestFactory.AliceDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        var updated = await _chatRepo.GetByIdAsync(msgId);
        updated!.IsTombstone.Should().BeTrue();
        updated.Content.Should().Be("This message was deleted by a channel administrator");
        updated.DeletedBy.Should().Be(adminId);
    }

    [Test]
    public async Task HandleInboundAsync_GroupAdminTombstone_WhenNonAdmin_ReturnsUnauthorizedRole()
    {
        var authorId = PublicIdentityId.New();
        var nonAdminId = PublicIdentityId.New();
        var group = ChatTestFactory.CreateGroupChannel(_timeProvider, activeMembers: new[] { authorId, nonAdminId });
        var adminId = group.Members.First().Id;
        await _channelRepo.SaveGroupAsync(group);

        var msgId = PayloadId.New();
        var message = new ChatMessage(msgId, group.Id, authorId, _timeProvider.UtcNowUnixMs, "Normal text");
        await _chatRepo.AddAsync(message);

        // Non-admin member tries to tombstone other user's message
        var tombstoneDto = new MessageTombstoneDto(
            msgId,
            group.Id,
            _timeProvider.UtcNowUnixMs + 100);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Tombstone, _serializer.Serialize(tombstoneDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(group.Id, adminId, nonAdminId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNAUTHORIZED_ROLE");
    }

    [Test]
    public async Task HandleInboundAsync_GroupMessage_AppendsToGroupChannelAggregate()
    {
        var senderId = PublicIdentityId.New();
        var group = ChatTestFactory.CreateGroupChannel(_timeProvider, activeMembers: new[] { senderId });
        var adminId = group.Members.First().Id;
        await _channelRepo.SaveGroupAsync(group);

        var msgId = PayloadId.New();
        var msgDto = new ChatMessageDto(
            msgId,
            group.Id,
            _timeProvider.UtcNowUnixMs,
            "Group hello!",
            Array.Empty<MentionDto>(),
            null,
            null,
            Array.Empty<MediaAttachmentDto>(),
            null);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Message, _serializer.Serialize(msgDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(group.Id, adminId, senderId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue();
        var persistedGroup = await _channelRepo.GetGroupByIdAsync(group.Id);
        persistedGroup!.Payloads.Should().ContainSingle(p => p.Id == msgId);
    }

    [Test]
    public async Task GroupMessageBeforeRosterSync_ReconcilesAndDeliversMessage()
    {
        // Sender is only invited locally — their promotion committed on the relay but
        // hasn't synced yet. Append fails SENDER_NOT_MEMBER; the handler must reconcile
        // once and retry rather than dropping the message.
        var senderId = PublicIdentityId.New();
        var group = ChatTestFactory.CreateGroupChannel(_timeProvider);
        var adminId = group.Members.First().Id;
        group.InviteMember(adminId, senderId, ChannelRole.Member, _timeProvider).IsSuccess.Should().BeTrue();
        await _channelRepo.SaveGroupAsync(group);

        var synchronizer = new FakeGroupStateSynchronizer
        {
            OnReconcile = async (channelId, _, ct) =>
            {
                var reloaded = await _channelRepo.GetGroupByIdAsync(channelId, ct);
                reloaded!.PromotePendingMember(senderId, _timeProvider).IsSuccess.Should().BeTrue();
                await _channelRepo.SaveGroupAsync(reloaded, ct);
            }
        };
        var handler = new ChatPayloadHandler(
            _chatRepo,
            _channelRepo,
            _invitationRepo,
            _serializer,
            _timeProvider,
            _payloadSender,
            _unknownGroupCache,
            blobStorage: _blobStorage,
            _peerProfileRepo,
            _profileDeliveryClient,
            _profileManager,
            _cryptoEngine,
            _peerMailboxRoutingRepo,
            _eventPublisher,
            _introConsentRepo,
            _contactRepo,
            _groupLifecycleService,
            _relayDirectory,
            ConfirmerFactory.Create(_channelRepo, synchronizer: synchronizer, maxAttempts: 3),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ChatPayloadHandler>.Instance);

        var msgId = PayloadId.New();
        var msgDto = new ChatMessageDto(
            msgId,
            group.Id,
            _timeProvider.UtcNowUnixMs,
            "Group hello!",
            Array.Empty<MentionDto>(),
            null,
            null,
            Array.Empty<MediaAttachmentDto>(),
            null);

        var envelope = new ChatPayloadEnvelopeDto(ChatPayloadType.Message, _serializer.Serialize(msgDto), Array.Empty<byte>());
        var context = new InboundPayloadContext(group.Id, adminId, senderId, ChatTestFactory.BobDeviceId, AppId.Chat, _serializer.Serialize(envelope), _timeProvider.UtcNow);

        var result = await handler.HandleInboundAsync(context);

        result.IsSuccess.Should().BeTrue($"reconcile-and-retry must deliver lagging member's message, got {result.Error.Description}");
        synchronizer.CallCount.Should().BeGreaterThan(0, "a roster reconcile must run before retrying the append");
        var persistedGroup = await _channelRepo.GetGroupByIdAsync(group.Id);
        persistedGroup!.Payloads.Should().ContainSingle(p => p.Id == msgId);
    }

    [Test]
    public async Task HandleInboundAsync_WhenMessageReceivedOnDirectChannel_WithPayloadSender_EnqueuesDeliveryReceipt()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var payloadSender = new TestPayloadSender();
        var handler = new ChatPayloadHandler(
            _chatRepo,
            _channelRepo,
            _invitationRepo,
            _serializer,
            _timeProvider,
            payloadSender,
            _unknownGroupCache,
            blobStorage: new FakeBlobStorageService(),
            _peerProfileRepo,
            _profileDeliveryClient,
            _profileManager,
            _cryptoEngine,
            new FakePeerMailboxRoutingRepository(),
            _eventPublisher,
            _introConsentRepo,
            _contactRepo,
            new FakeGroupLifecycleService(),
            new FakeRelayDirectory(),
            ConfirmerFactory.Create(_channelRepo),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ChatPayloadHandler>.Instance);


        var msgId = PayloadId.New();
        var msgDto = new ChatMessageDto(
            msgId,
            channel.Id,
            _timeProvider.UtcNowUnixMs,
            "Hello, world!",
            Array.Empty<MentionDto>(),
            null,
            null,
            Array.Empty<MediaAttachmentDto>(),
            null);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.Message,
            _serializer.Serialize(msgDto),
            new byte[128]);
        var rawPayload = _serializer.Serialize(envelope);

        var context = new InboundPayloadContext(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            rawPayload,
            _timeProvider.UtcNow);

        var result = await handler.HandleInboundAsync(context);
        result.IsSuccess.Should().BeTrue();

        payloadSender.SentPayloads.Should().HaveCount(1);
        var sent = payloadSender.SentPayloads[0];
        sent.ChannelId.Should().Be(channel.Id);
        sent.SenderIdentityId.Should().Be(channel.OwnerIdentityId);
        sent.RecipientIdentityId.Should().Be(channel.RemotePeerId);
        sent.RecipientDeviceId.Should().Be(ChatTestFactory.BobDeviceId);
        sent.AppId.Should().Be(AppId.Chat);

        var outerResult = _serializer.Deserialize<ChatPayloadEnvelopeDto>(sent.Payload);
        outerResult.IsSuccess.Should().BeTrue();
        var outerEnvelope = outerResult.Value;
        outerEnvelope.Type.Should().Be(ChatPayloadType.DeliveryReceipt);

        var innerResult = _serializer.Deserialize<DeliveryReceiptDto>(outerEnvelope.Data);
        innerResult.IsSuccess.Should().BeTrue();
        var receipt = innerResult.Value;
        receipt.ChannelId.Should().Be(channel.Id);
        receipt.UpToPayloadId.Should().Be(msgId);
        receipt.DeliveredAtUnixMs.Should().Be((ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds());
    }

    [Test]
    public async Task HandleInboundAsync_WhenDeliveryReceiptReceived_WithValidSender_MarksTargetAndPrecedingMessagesDelivered()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msg1 = new ChatMessage(
            PayloadId.New(),
            channel.Id,
            channel.OwnerIdentityId,
            1000,
            "First message");
        var msg2 = new ChatMessage(
            PayloadId.New(),
            channel.Id,
            channel.OwnerIdentityId,
            2000,
            "Second message");
        var msg3 = new ChatMessage(
            PayloadId.New(),
            channel.Id,
            channel.OwnerIdentityId,
            3000,
            "Third message");

        await _chatRepo.AddAsync(msg1);
        await _chatRepo.AddAsync(msg2);
        await _chatRepo.AddAsync(msg3);

        _timeProvider.Advance(TimeSpan.FromSeconds(5));
        ulong receiptReceivedAtMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();

        var receiptDto = new DeliveryReceiptDto(
            channel.Id,
            msg2.Id,
            receiptReceivedAtMs);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.DeliveryReceipt,
            _serializer.Serialize(receiptDto),
            Array.Empty<byte>());

        var context = new InboundPayloadContext(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);
        result.IsSuccess.Should().BeTrue();

        var updated1 = await _chatRepo.GetByIdAsync(msg1.Id);
        var updated2 = await _chatRepo.GetByIdAsync(msg2.Id);
        var updated3 = await _chatRepo.GetByIdAsync(msg3.Id);

        updated1!.DeliveredAtUnixMs.Should().Be(receiptReceivedAtMs);
        updated1.ReadAtUnixMs.Should().BeNull();

        updated2!.DeliveredAtUnixMs.Should().Be(receiptReceivedAtMs);
        updated2.ReadAtUnixMs.Should().BeNull();

        updated3!.DeliveredAtUnixMs.Should().BeNull();
        updated3.ReadAtUnixMs.Should().BeNull();
    }

    [Test]
    public async Task HandleInboundAsync_WhenReadReceiptReceived_WithValidSender_MarksTargetAndPrecedingMessagesReadAndDelivered()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msg1 = new ChatMessage(
            PayloadId.New(),
            channel.Id,
            channel.OwnerIdentityId,
            1000,
            "First message");
        var msg2 = new ChatMessage(
            PayloadId.New(),
            channel.Id,
            channel.OwnerIdentityId,
            2000,
            "Second message");

        await _chatRepo.AddAsync(msg1);
        await _chatRepo.AddAsync(msg2);

        _timeProvider.Advance(TimeSpan.FromSeconds(10));
        ulong readTimeMs = (ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds();

        var receiptDto = new ReadReceiptDto(
            channel.Id,
            msg2.Id,
            readTimeMs);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.ReadReceipt,
            _serializer.Serialize(receiptDto),
            Array.Empty<byte>());

        var context = new InboundPayloadContext(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);
        result.IsSuccess.Should().BeTrue();

        var updated1 = await _chatRepo.GetByIdAsync(msg1.Id);
        var updated2 = await _chatRepo.GetByIdAsync(msg2.Id);

        updated1!.ReadAtUnixMs.Should().Be(readTimeMs);
        updated1.DeliveredAtUnixMs.Should().Be(readTimeMs);

        updated2!.ReadAtUnixMs.Should().Be(readTimeMs);
        updated2.DeliveredAtUnixMs.Should().Be(readTimeMs);
    }

    [Test]
    public async Task HandleInboundAsync_WhenDeliveryReceiptReceived_AttributesDelivererToAuthenticatedSender()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msg = new ChatMessage(
            PayloadId.New(),
            channel.Id,
            channel.OwnerIdentityId,
            1000,
            "Outgoing message");
        await _chatRepo.AddAsync(msg);

        // No deliverer ID on the wire: the receipt is attributed to the authenticated sender.
        var receipt = new DeliveryReceiptDto(
            channel.Id,
            msg.Id,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.DeliveryReceipt,
            _serializer.Serialize(receipt),
            Array.Empty<byte>());

        var context = new InboundPayloadContext(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);
        result.IsSuccess.Should().BeTrue();

        var updated = await _chatRepo.GetByIdAsync(msg.Id);
        updated!.DeliveredAtUnixMs.Should().Be((ulong)_timeProvider.UtcNow.ToUnixTimeMilliseconds());
    }

    [Test]
    public async Task HandleInboundAsync_WhenDeliveryReceiptReceived_WithMismatchedChannel_ReturnsChannelMismatchAndDoesNotMutate()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msg = new ChatMessage(
            PayloadId.New(),
            channel.Id,
            channel.OwnerIdentityId,
            1000,
            "Outgoing message");
        await _chatRepo.AddAsync(msg);

        var otherChannelId = ChannelId.New();
        var mismatchedReceipt = new DeliveryReceiptDto(
            otherChannelId,
            msg.Id,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.DeliveryReceipt,
            _serializer.Serialize(mismatchedReceipt),
            Array.Empty<byte>());

        var context = new InboundPayloadContext(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CHANNEL_MISMATCH");

        var unmutated = await _chatRepo.GetByIdAsync(msg.Id);
        unmutated!.DeliveredAtUnixMs.Should().BeNull();
    }

    [Test]
    public async Task HandleInboundAsync_SystemNotice_MemberLeft_IsInformationalOnly_DoesNotMutateMembership()
    {
        var memberToEvict = PublicIdentityId.New();
        var group = ChatTestFactory.CreateGroupChannel(_timeProvider, activeMembers: new[] { memberToEvict });
        var adminId = group.Members.First().Id;
        await _channelRepo.SaveGroupAsync(group);

        var directChannelId = ChannelId.New();
        var noticeDto = new SystemNoticeDto(
            group.Id,
            SystemNoticeType.MemberLeft,
            memberToEvict,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.SystemNotice,
            _serializer.Serialize(noticeDto),
            Array.Empty<byte>());

        var context = new InboundPayloadContext(
            directChannelId,
            ChatTestFactory.BobId,
            adminId,
            ChatTestFactory.AliceDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);
        result.IsSuccess.Should().BeTrue();

        // SIM-008: roster system notices are informational only — membership convergence
        // happens exclusively through relay-signed group changes, never through notices.
        var updatedGroup = await _channelRepo.GetGroupByIdAsync(group.Id);
        updatedGroup.Should().NotBeNull();
        updatedGroup!.Members.Select(m => m.Id).Should().Contain(memberToEvict);
        _eventPublisher.PublishedEvents
            .OfType<GroupMemberRemovedApplicationEvent>()
            .Should().BeEmpty();
    }

    [Test]
    public async Task HandleInboundAsync_SystemNotice_MemberJoined_IsInformationalOnly_DoesNotMutateMembership()
    {
        var group = ChatTestFactory.CreateGroupChannel(_timeProvider);
        var adminId = group.Members.First().Id;
        var newMemberId = PublicIdentityId.New();
        await _channelRepo.SaveGroupAsync(group);

        var directChannelId = ChannelId.New();
        var noticeDto = new SystemNoticeDto(
            group.Id,
            SystemNoticeType.MemberJoined,
            newMemberId,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.SystemNotice,
            _serializer.Serialize(noticeDto),
            Array.Empty<byte>());

        var context = new InboundPayloadContext(
            directChannelId,
            ChatTestFactory.BobId,
            adminId,
            ChatTestFactory.AliceDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);
        result.IsSuccess.Should().BeTrue();

        // SIM-008: roster system notices are informational only — membership convergence
        // happens exclusively through relay-signed group changes, never through notices.
        var updatedGroup = await _channelRepo.GetGroupByIdAsync(group.Id);
        updatedGroup.Should().NotBeNull();
        updatedGroup!.Members.Select(m => m.Id).Should().NotContain(newMemberId);
    }

    [Test]
    public async Task HandleInboundAsync_GroupInvitationResponseAccepted_DoesNotMutateMembership_PublishesEvent()
    {
        // SIM-008: invitation responses are plain notifications. Membership convergence happens
        // exclusively through relay-signed group changes fanned out by the lifecycle service.
        var group = ChatTestFactory.CreateGroupChannel(_timeProvider);
        var inviterId = group.Members.First().Id;
        await _channelRepo.SaveGroupAsync(group);

        var responderId = PublicIdentityId.New();
        var responseDto = new GroupInvitationResponseDto(
            InvitationId.New(),
            group.Id,
            Accepted: true,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.GroupInvitationResponse,
            _serializer.Serialize(responseDto),
            Array.Empty<byte>());

        var context = new InboundPayloadContext(
            ChannelId.New(),
            inviterId,
            responderId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);
        result.IsSuccess.Should().BeTrue(result.Error.Code + ": " + result.Error.Description);

        var updatedGroup = await _channelRepo.GetGroupByIdAsync(group.Id);
        updatedGroup!.Members.Select(m => m.Id).Should().NotContain(responderId);
        _eventPublisher.PublishedEvents.Should().ContainSingle(e => e is GroupInvitationResponseReceivedApplicationEvent);
    }

    [Test]
    public async Task HandleInboundAsync_GroupInvitationResponseDeclined_DoesNotAddResponderButPublishesEvent()
    {
        var group = ChatTestFactory.CreateGroupChannel(_timeProvider);
        var inviterId = group.Members.First().Id;
        await _channelRepo.SaveGroupAsync(group);

        var responderId = PublicIdentityId.New();
        var responseDto = new GroupInvitationResponseDto(
            InvitationId.New(),
            group.Id,
            Accepted: false,
            _timeProvider.UtcNowUnixMs);

        var envelope = new ChatPayloadEnvelopeDto(
            ChatPayloadType.GroupInvitationResponse,
            _serializer.Serialize(responseDto),
            Array.Empty<byte>());

        var context = new InboundPayloadContext(
            ChannelId.New(),
            inviterId,
            responderId,
            ChatTestFactory.BobDeviceId,
            AppId.Chat,
            _serializer.Serialize(envelope),
            _timeProvider.UtcNow);

        var result = await _sut.HandleInboundAsync(context);
        result.IsSuccess.Should().BeTrue(result.Error.Code + ": " + result.Error.Description);

        var updatedGroup = await _channelRepo.GetGroupByIdAsync(group.Id);
        updatedGroup!.Members.Select(m => m.Id).Should().NotContain(responderId);
        _eventPublisher.PublishedEvents.Should().ContainSingle(e => e is GroupInvitationResponseReceivedApplicationEvent);
    }

    #endregion
}
