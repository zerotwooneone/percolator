using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Features.Reactions;
using Percolator.Apps.Chat.Tests.TestDoubles;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.Features.Messaging;

[TestFixture]
public class ChatServiceTests
{
    private InMemoryChatMessageRepository _chatRepo = null!;
    private InMemoryChannelRepository _channelRepo = null!;
    private TestPayloadSender _payloadSender = null!;
    private TestPayloadSerializer _serializer = null!;
    private FakeDateTimeProvider _timeProvider = null!;
    private FakeBlobStorageService _blobStorage = null!;
    private InMemoryPeerIntroductionConsentRepository _introConsentRepo = null!;
    private FakePeerInvitationService _invitationService = null!;
    private InMemoryPeerContactRepository _contactRepo = null!;
    private FakePeerConnectionService _peerConnectionService = null!;
    private RecordingEventPublisher _eventPublisher = null!;
    private ChatService _sut = null!;

    [SetUp]
    public void SetUp()
    {
        _chatRepo = new InMemoryChatMessageRepository();
        _channelRepo = new InMemoryChannelRepository();
        _payloadSender = new TestPayloadSender();
        _serializer = new TestPayloadSerializer();
        _timeProvider = new FakeDateTimeProvider(new DateTimeOffset(2026, 10, 10, 12, 0, 0, 123, TimeSpan.Zero)); // fractional ms
        _blobStorage = new FakeBlobStorageService();
        _introConsentRepo = new InMemoryPeerIntroductionConsentRepository();
        _invitationService = new FakePeerInvitationService();
        _contactRepo = new InMemoryPeerContactRepository();
        _peerConnectionService = new FakePeerConnectionService();
        _eventPublisher = new RecordingEventPublisher();

        _sut = new ChatService(
            _chatRepo,
            _channelRepo,
            _payloadSender,
            _serializer,
            _timeProvider,
            _blobStorage,
            _introConsentRepo,
            _invitationService,
            _contactRepo,
            _peerConnectionService,
            _eventPublisher);
    }


    [Test]
    public async Task SendMessageAsync_ValidText_AppendsChannelPayload_AndDispatchesPaddedEnvelope()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var cmd = ChatTestFactory.CreateSendMessageCommand(
            channelId: channel.Id,
            authorId: channel.OwnerIdentityId,
            recipientId: channel.RemotePeerId,
            content: "Hello world!");

        var result = await _sut.SendMessageAsync(cmd);

        result.IsSuccess.Should().BeTrue();
        var messageId = result.Value;

        // Persisted to chat repository
        var savedRecord = await _chatRepo.GetByIdAsync(messageId);
        savedRecord.Should().NotBeNull();
        savedRecord!.Content.Should().Be("Hello world!");

        // Appended to domain channel aggregate
        channel.Payloads.Should().ContainSingle(p => p.Id == messageId);

        // Dispatched via IPayloadSender with padding
        _payloadSender.SentPayloads.Should().ContainSingle();
        var sent = _payloadSender.SentPayloads[0];
        sent.ChannelId.Should().Be(channel.Id);
        sent.AppId.Should().Be(AppId.Chat);

        var envelopeResult = _serializer.Deserialize<ChatPayloadEnvelopeDto>(sent.Payload);
        envelopeResult.IsSuccess.Should().BeTrue();
        var envelope = envelopeResult.Value;
        envelope.Type.Should().Be(ChatPayloadType.Message);
        envelope.Padding.Length.Should().BeGreaterThan(0);
    }

    [Test]
    public async Task SendMessageAsync_SanitizesMediaAttachmentFilenamesBeforeDispatch()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var unsanitizedPhoto = new MediaAttachmentDto(
            new BlobId("0123456789abcdef"),
            "IMG_20261010_120000.jpg",
            "image/jpeg",
            2048,
            800,
            600,
            null,
            null);

        var cmd = ChatTestFactory.CreateSendMessageCommand(
            channelId: channel.Id,
            authorId: channel.OwnerIdentityId,
            recipientId: channel.RemotePeerId,
            content: "Photo attached",
            attachments: new[] { unsanitizedPhoto });

        var result = await _sut.SendMessageAsync(cmd);
        result.IsSuccess.Should().BeTrue();

        var saved = await _chatRepo.GetByIdAsync(result.Value);
        saved!.Attachments.Should().ContainSingle();
        saved.Attachments[0].FileName.Should().BeNull();
    }

    [Test]
    public async Task SendMessageAsync_GroupChannel_AppendsChannelPayloadToGroupAggregate()
    {
        var group = ChatTestFactory.CreateGroupChannel(_timeProvider);
        await _channelRepo.SaveGroupAsync(group);

        var creatorId = group.Members.First().Id;
        var cmd = ChatTestFactory.CreateSendMessageCommand(
            channelId: group.Id,
            authorId: creatorId,
            recipientId: null,
            content: "Hello group!");

        var result = await _sut.SendMessageAsync(cmd);

        result.IsSuccess.Should().BeTrue();
        var messageId = result.Value;

        // Appended to group domain channel aggregate
        var persistedGroup = await _channelRepo.GetGroupByIdAsync(group.Id);
        persistedGroup!.Payloads.Should().ContainSingle(p => p.Id == messageId);
    }

    [Test]
    public async Task SendMessageAsync_ClampsTimestampToUnixMilliseconds()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var cmd = ChatTestFactory.CreateSendMessageCommand(channelId: channel.Id, authorId: channel.OwnerIdentityId, recipientId: channel.RemotePeerId);

        var result = await _sut.SendMessageAsync(cmd);
        result.IsSuccess.Should().BeTrue();

        var saved = await _chatRepo.GetByIdAsync(result.Value);
        saved!.TimestampUnixMs.Should().Be(_timeProvider.UtcNowUnixMs);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public async Task SendMessageAsync_WithInvalidOrEmptyContent_ReturnsValidationError(string? invalidContent)
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var cmd = ChatTestFactory.CreateSendMessageCommand(channelId: channel.Id, content: invalidContent!);

        var result = await _sut.SendMessageAsync(cmd);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_CONTENT");
    }

    [Test]
    public async Task EditMessageAsync_Within24HourWindow_UpdatesRepository_AndDispatchesEditDto()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var sendCmd = ChatTestFactory.CreateSendMessageCommand(channelId: channel.Id, authorId: channel.OwnerIdentityId, recipientId: channel.RemotePeerId, content: "Original");
        var sendResult = await _sut.SendMessageAsync(sendCmd);
        var messageId = sendResult.Value;

        // Advance 2 hours
        _timeProvider.Advance(TimeSpan.FromHours(2));

        var editCmd = new EditMessageCommand(
            messageId,
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            DeliveryRoute.RelayedOneToOne,
            "Updated content");

        var editResult = await _sut.EditMessageAsync(editCmd);

        editResult.IsSuccess.Should().BeTrue();
        var updated = await _chatRepo.GetByIdAsync(messageId);
        updated!.Content.Should().Be("Updated content");
        updated.EditedAtUnixMs.Should().Be(_timeProvider.UtcNowUnixMs);

        // Edit dispatched
        var lastSent = _payloadSender.SentPayloads.Last();
        var envelope = _serializer.Deserialize<ChatPayloadEnvelopeDto>(lastSent.Payload).Value;
        envelope.Type.Should().Be(ChatPayloadType.Edit);
    }

    [Test]
    public async Task EditMessageAsync_Past24HourWindow_ReturnsEditWindowExpiredError()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var sendCmd = ChatTestFactory.CreateSendMessageCommand(channelId: channel.Id, authorId: channel.OwnerIdentityId, recipientId: channel.RemotePeerId, content: "Original");
        var sendResult = await _sut.SendMessageAsync(sendCmd);
        var messageId = sendResult.Value;

        // Advance 25 hours
        _timeProvider.Advance(TimeSpan.FromHours(25));

        var editCmd = new EditMessageCommand(
            messageId,
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            DeliveryRoute.RelayedOneToOne,
            "Late edit");

        var editResult = await _sut.EditMessageAsync(editCmd);

        editResult.IsFailure.Should().BeTrue();
        editResult.Error.Code.Should().Be("EDIT_WINDOW_EXPIRED");
    }

    [Test]
    public async Task EditMessageAsync_ByNonAuthor_ReturnsUnauthorizedError()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var sendCmd = ChatTestFactory.CreateSendMessageCommand(channelId: channel.Id, authorId: channel.OwnerIdentityId, recipientId: channel.RemotePeerId, content: "Original");
        var sendResult = await _sut.SendMessageAsync(sendCmd);
        var messageId = sendResult.Value;

        var editCmd = new EditMessageCommand(
            messageId,
            channel.Id,
            channel.RemotePeerId, // Non-author
            channel.OwnerIdentityId,
            ChatTestFactory.AliceDeviceId,
            DeliveryRoute.RelayedOneToOne,
            "Spoofed edit");

        var editResult = await _sut.EditMessageAsync(editCmd);

        editResult.IsFailure.Should().BeTrue();
        editResult.Error.Code.Should().Be("UNAUTHORIZED_AUTHOR");
    }

    [Test]
    public async Task DeleteMessageAsync_Author_MarksTombstone_PurgesLocalBlobs_AndDispatchesTombstoneDto()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var blobId = new BlobId("deadbeef01234567");
        var attachment = new MediaAttachmentDto(blobId, "report.pdf", "application/pdf", 4096, null, null, null, null);

        var sendCmd = ChatTestFactory.CreateSendMessageCommand(
            channelId: channel.Id,
            authorId: channel.OwnerIdentityId,
            recipientId: channel.RemotePeerId,
            content: "To be deleted",
            attachments: new[] { attachment });
        var sendResult = await _sut.SendMessageAsync(sendCmd);
        var messageId = sendResult.Value;

        var deleteCmd = new DeleteMessageCommand(
            messageId,
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            DeliveryRoute.RelayedOneToOne);

        var deleteResult = await _sut.DeleteMessageAsync(deleteCmd);

        deleteResult.IsSuccess.Should().BeTrue();
        var record = await _chatRepo.GetByIdAsync(messageId);
        record!.IsTombstone.Should().BeTrue();
        record.Content.Should().Be("This message was deleted");
        _blobStorage.DeletedBlobs.Should().ContainSingle(b => b == blobId);

        var lastSent = _payloadSender.SentPayloads.Last();
        var envelope = _serializer.Deserialize<ChatPayloadEnvelopeDto>(lastSent.Payload).Value;
        envelope.Type.Should().Be(ChatPayloadType.Tombstone);
    }

    [Test]
    public async Task DeleteMessageAsync_GroupAdmin_CanDeleteOtherMemberMessage()
    {
        var memberId = PublicIdentityId.New();
        var group = ChatTestFactory.CreateGroupChannel(_timeProvider, activeMembers: new[] { memberId });
        var adminId = group.Members.First().Id;
        await _channelRepo.SaveGroupAsync(group);

        var sendCmd = ChatTestFactory.CreateSendMessageCommand(channelId: group.Id, authorId: memberId, recipientId: null, content: "Spam");
        var sendResult = await _sut.SendMessageAsync(sendCmd);
        var messageId = sendResult.Value;

        // Group creator is admin
        var deleteCmd = new DeleteMessageCommand(
            messageId,
            group.Id,
            adminId,
            null,
            ChatTestFactory.BobDeviceId,
            DeliveryRoute.RelayedOneToOne);

        var deleteResult = await _sut.DeleteMessageAsync(deleteCmd);

        deleteResult.IsSuccess.Should().BeTrue();
        var record = await _chatRepo.GetByIdAsync(messageId);
        record!.IsTombstone.Should().BeTrue();
        record.Content.Should().Be("This message was deleted by a channel administrator");
        record.DeletedBy.Should().Be(adminId);
    }

    [Test]
    public async Task AddReactionAsync_RepeatedCalls_AreIdempotent()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var sendCmd = ChatTestFactory.CreateSendMessageCommand(channelId: channel.Id, authorId: channel.OwnerIdentityId, recipientId: channel.RemotePeerId, content: "Nice work");
        var sendResult = await _sut.SendMessageAsync(sendCmd);
        var messageId = sendResult.Value;

        var emoji = Emoji.Create("\ud83d\ude80").Value;
        var reactCmd = new AddReactionCommand(
            messageId,
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            DeliveryRoute.RelayedOneToOne,
            emoji);

        var first = await _sut.AddReactionAsync(reactCmd);
        var second = await _sut.AddReactionAsync(reactCmd);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();

        var record = await _chatRepo.GetByIdAsync(messageId);
        record!.Reactions.Should().HaveCount(1);
    }

    [Test]
    public async Task MarkAsReadAsync_AdvancesCursor_PreservesReceiptBasedExpiry_AndDispatchesReadReceiptDto()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        var originalExpiry = _timeProvider.UtcNowUnixMs + 60_000UL;
        var incomingDisappearingMsg = new ChatMessage(
            msgId,
            channel.Id,
            channel.RemotePeerId,
            _timeProvider.UtcNowUnixMs,
            "View once secret",
            expiresAtUnixMs: originalExpiry);
        await _chatRepo.AddAsync(incomingDisappearingMsg);

        _timeProvider.Advance(TimeSpan.FromMinutes(5));
        ulong readTimestampMs = _timeProvider.UtcNowUnixMs;

        var readCmd = new MarkAsReadCommand(
            channel.Id,
            channel.OwnerIdentityId,
            msgId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            DeliveryRoute.RelayedOneToOne);

        var result = await _sut.MarkAsReadAsync(readCmd);

        result.IsSuccess.Should().BeTrue();
        var updatedMsg = await _chatRepo.GetByIdAsync(msgId);
        updatedMsg!.ReadAtUnixMs.Should().Be(readTimestampMs);
        updatedMsg.ExpiresAtUnixMs.Should().Be(originalExpiry);

        var lastSent = _payloadSender.SentPayloads.Last();
        var envelope = _serializer.Deserialize<ChatPayloadEnvelopeDto>(lastSent.Payload).Value;
        envelope.Type.Should().Be(ChatPayloadType.ReadReceipt);
    }

    [Test]
    public async Task MarkAsReadAsync_SendPolicy_PublishesChannelMessagesReadEvent()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        await _chatRepo.AddAsync(new ChatMessage(
            msgId, channel.Id, channel.RemotePeerId, _timeProvider.UtcNowUnixMs, "unread"));

        var readCmd = new MarkAsReadCommand(
            channel.Id,
            channel.OwnerIdentityId,
            msgId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            DeliveryRoute.RelayedOneToOne,
            ReadReceiptPolicy.Send);

        var result = await _sut.MarkAsReadAsync(readCmd);

        result.IsSuccess.Should().BeTrue();
        _eventPublisher.PublishedEvents.OfType<ChannelMessagesReadEvent>()
            .Should().ContainSingle(e =>
                e.ChannelId == channel.Id &&
                e.UpToPayloadId == msgId &&
                e.OwnerIdentityId == channel.OwnerIdentityId &&
                e.ReaderIdentityId == channel.OwnerIdentityId);
        // Send policy still emits the wire receipt.
        _payloadSender.SentPayloads.Should().ContainSingle();
    }

    [Test]
    public async Task MarkAsReadAsync_LocalOnlyPolicy_MarksLocally_WithoutReceiptPayload()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var msgId = PayloadId.New();
        await _chatRepo.AddAsync(new ChatMessage(
            msgId, channel.Id, channel.RemotePeerId, _timeProvider.UtcNowUnixMs, "unread"));

        var readCmd = new MarkAsReadCommand(
            channel.Id,
            channel.OwnerIdentityId,
            msgId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            DeliveryRoute.RelayedOneToOne,
            ReadReceiptPolicy.LocalOnly);

        var result = await _sut.MarkAsReadAsync(readCmd);

        result.IsSuccess.Should().BeTrue();
        var updated = await _chatRepo.GetByIdAsync(msgId);
        updated!.ReadAtUnixMs.Should().NotBeNull("local unread clearing always runs");
        _payloadSender.SentPayloads.Should().BeEmpty("LocalOnly emits zero receipt traffic");
        _eventPublisher.PublishedEvents.OfType<ChannelMessagesReadEvent>()
            .Should().ContainSingle(e => e.ChannelId == channel.Id && e.UpToPayloadId == msgId);
    }

    [Test]
    public async Task MarkAsReadAsync_BulkComparison_UsesReceiveOrderingKey_NotSenderTimestamp()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        // Peer clock runs fast: these sender timestamps disagree with receive order.
        var receivedFirst = new ChatMessage(
            PayloadId.New(), channel.Id, channel.RemotePeerId, 1500UL, "received first, claims late",
            receivedAtUnixMs: 900UL);
        var target = new ChatMessage(
            PayloadId.New(), channel.Id, channel.RemotePeerId, 1000UL, "mark up to here",
            receivedAtUnixMs: 1000UL);
        var receivedAfter = new ChatMessage(
            PayloadId.New(), channel.Id, channel.RemotePeerId, 800UL, "claims early, received after",
            receivedAtUnixMs: 1200UL);

        await _chatRepo.AddAsync(receivedFirst);
        await _chatRepo.AddAsync(target);
        await _chatRepo.AddAsync(receivedAfter);

        var readCmd = new MarkAsReadCommand(
            channel.Id,
            channel.OwnerIdentityId,
            target.Id,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            DeliveryRoute.RelayedOneToOne);

        var result = await _sut.MarkAsReadAsync(readCmd);

        result.IsSuccess.Should().BeTrue();
        (await _chatRepo.GetByIdAsync(receivedFirst.Id))!.ReadAtUnixMs.Should().NotBeNull(
            "ordering key 900 <= 1000 — it was received before the target");
        (await _chatRepo.GetByIdAsync(receivedAfter.Id))!.ReadAtUnixMs.Should().BeNull(
            "ordering key 1200 > 1000 — received after the target despite its early sender timestamp");
    }

    [Test]
    public async Task SendMessageAsync_PublishesChannelPayloadAppendedEvent()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var cmd = ChatTestFactory.CreateSendMessageCommand(
            channelId: channel.Id,
            authorId: channel.OwnerIdentityId,
            recipientId: channel.RemotePeerId,
            content: "Sidebar should refresh");

        var result = await _sut.SendMessageAsync(cmd);

        result.IsSuccess.Should().BeTrue();
        _eventPublisher.PublishedEvents.OfType<ChannelPayloadAppendedEvent>()
            .Should().ContainSingle(e =>
                e.ChannelId == channel.Id &&
                e.PayloadId == result.Value &&
                e.OwnerIdentityId == channel.OwnerIdentityId &&
                e.SenderIdentityId == channel.OwnerIdentityId);
    }

    [Test]
    public async Task EditMessageAsync_PublishesChannelPayloadAppendedEvent()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var sendCmd = ChatTestFactory.CreateSendMessageCommand(
            channelId: channel.Id, authorId: channel.OwnerIdentityId, recipientId: channel.RemotePeerId, content: "Original");
        var messageId = (await _sut.SendMessageAsync(sendCmd)).Value;
        _eventPublisher.PublishedEvents.Clear();

        var editResult = await _sut.EditMessageAsync(new EditMessageCommand(
            messageId,
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            DeliveryRoute.RelayedOneToOne,
            "Edited"));

        editResult.IsSuccess.Should().BeTrue();
        _eventPublisher.PublishedEvents.OfType<ChannelPayloadAppendedEvent>()
            .Should().ContainSingle(e => e.ChannelId == channel.Id && e.PayloadId == messageId);
    }

    [Test]
    public async Task DeleteMessageAsync_PublishesChannelPayloadAppendedEvent()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var sendCmd = ChatTestFactory.CreateSendMessageCommand(
            channelId: channel.Id, authorId: channel.OwnerIdentityId, recipientId: channel.RemotePeerId, content: "Soon deleted");
        var messageId = (await _sut.SendMessageAsync(sendCmd)).Value;
        _eventPublisher.PublishedEvents.Clear();

        var deleteResult = await _sut.DeleteMessageAsync(new DeleteMessageCommand(
            messageId,
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            DeliveryRoute.RelayedOneToOne));

        deleteResult.IsSuccess.Should().BeTrue();
        _eventPublisher.PublishedEvents.OfType<ChannelPayloadAppendedEvent>()
            .Should().ContainSingle(e => e.ChannelId == channel.Id && e.PayloadId == messageId);
    }

    [Test]
    public async Task SendMessageAsync_GroupChannel_ResolvesRelayedGroupRoute()
    {
        var group = ChatTestFactory.CreateGroupChannel(_timeProvider);
        await _channelRepo.SaveGroupAsync(group);

        var creatorId = group.Members.First().Id;
        var cmd = ChatTestFactory.CreateSendMessageCommand(
            channelId: group.Id,
            authorId: creatorId,
            recipientId: null,
            content: "Hello group!");

        var result = await _sut.SendMessageAsync(cmd);

        result.IsSuccess.Should().BeTrue();
        _payloadSender.SentPayloads.Should().ContainSingle();
        _payloadSender.SentPayloads[0].Route.Should().Be(DeliveryRoute.RelayedGroup,
            "the route is a property of the channel, not the caller's hardcoded command value");
    }

    [Test]
    public async Task SendMessageAsync_ChannelDisappearingTimer_StampsExpiresAtUnixMs()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        channel.SetDisappearingMessageTimer(60u).IsSuccess.Should().BeTrue();
        await _channelRepo.SaveDirectAsync(channel);

        var cmd = ChatTestFactory.CreateSendMessageCommand(
            channelId: channel.Id,
            authorId: channel.OwnerIdentityId,
            recipientId: channel.RemotePeerId,
            content: "Vanishing");

        var result = await _sut.SendMessageAsync(cmd);

        result.IsSuccess.Should().BeTrue();
        var saved = await _chatRepo.GetByIdAsync(result.Value);
        saved!.ExpiresAtUnixMs.Should().Be(_timeProvider.UtcNowUnixMs + 60_000UL);
    }

    [Test]
    public async Task SetDisappearingTimerAsync_PersistsTimer_AndPublishesTimerChangedEvent()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var result = await _sut.SetDisappearingTimerAsync(channel.Id, 120u);

        result.IsSuccess.Should().BeTrue();
        (await _channelRepo.GetDirectByIdAsync(channel.Id))!
            .DisappearingMessageTimerSeconds.Should().Be(120u);
        _eventPublisher.PublishedEvents.OfType<ChannelDisappearingTimerChangedEvent>()
            .Should().ContainSingle(e =>
                e.ChannelId == channel.Id &&
                e.TimerSeconds == 120u &&
                e.OwnerIdentityId == channel.OwnerIdentityId);
    }

    [Test]
    public async Task ShareProfileCapabilityAsync_DispatchesProfileCapabilityWithPadding()
    {
        var channel = ChatTestFactory.CreateDirectChannel(_timeProvider);
        await _channelRepo.SaveDirectAsync(channel);

        var profileKey = ProfileKey.Generate();
        var locator = BlindedProfileLocator.FromBytes(new byte[32]);

        var cmd = new ShareProfileCapabilityCommand(
            channel.Id,
            channel.OwnerIdentityId,
            channel.RemotePeerId,
            ChatTestFactory.BobDeviceId,
            profileKey,
            locator,
            Revision: 1,
            DeliveryRoute.RelayedOneToOne);

        var result = await _sut.ShareProfileCapabilityAsync(cmd);
        result.IsSuccess.Should().BeTrue();

        _payloadSender.SentPayloads.Should().ContainSingle();
        var sent = _payloadSender.SentPayloads[0];
        sent.ChannelId.Should().Be(channel.Id);
        sent.AppId.Should().Be(AppId.Chat);

        var envResult = _serializer.Deserialize<ChatPayloadEnvelopeDto>(sent.Payload);
        envResult.IsSuccess.Should().BeTrue();
        var env = envResult.Value;
        env.Type.Should().Be(ChatPayloadType.ProfileCapability);
        env.Padding.Length.Should().BeGreaterThan(0);

        var dtoResult = _serializer.Deserialize<ProfileCapabilityDto>(env.Data);
        dtoResult.IsSuccess.Should().BeTrue();
        var dto = dtoResult.Value;
        dto.AuthorId.Should().Be(channel.OwnerIdentityId);
        dto.ChannelId.Should().Be(channel.Id);
        dto.Revision.Should().Be(1);
        dto.ProfileKeyBytes.Should().Equal(profileKey.ToArray());
        dto.BlindedLocatorBytes.Should().Equal(locator.ToArray());
    }

    private sealed class FakeBlobStorageService : IBlobStorageService
    {
        public List<BlobId> DeletedBlobs { get; } = new();

        public ValueTask<DomainResult<BlobUploadResult>> UploadBlobAsync(
            BlobUploadRequest request,
            IProgress<TransferProgress>? progress = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public ValueTask<DomainResult<BlobUploadResult>> UploadGenesisBlobAsync(
            BlobUploadRequest request,
            PublicIdentityId initiatorId,
            RelayEndpoint relayEndpoint,
            IProgress<TransferProgress>? progress = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public ValueTask<DomainResult<BlobDownloadResult>> DownloadBlobAsync(
            BlobDownloadRequest request,
            IProgress<TransferProgress>? progress = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public bool IsCachedLocally(BlobId blobId) => true;

        public ValueTask DeleteLocalCacheAsync(BlobId blobId, CancellationToken ct = default)
        {
            DeletedBlobs.Add(blobId);
            return ValueTask.CompletedTask;
        }
    }
}
