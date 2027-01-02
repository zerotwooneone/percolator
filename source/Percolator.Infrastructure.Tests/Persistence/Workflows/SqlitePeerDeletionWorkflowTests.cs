namespace Percolator.Infrastructure.Tests.Persistence.Workflows;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Percolator.Application.Connections.Events;
using Percolator.Domain.Identities.Model;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Persistence.Workflows;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using Percolator.Infrastructure.Tests.Maintenance;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;
using ChannelId = Percolator.Domain.Channels.ValueObjects.ChannelId;

[TestFixture]
public sealed class SqlitePeerDeletionWorkflowTests
{
    private SqliteTestDb _testDb = null!;
    private FakeEventPublisher _events = null!;
    private SqlitePeerDeletionWorkflow _workflow = null!;

    private readonly PublicIdentityId _owner = PublicIdentityId.New();
    private readonly PublicIdentityId _peer = PublicIdentityId.New();
    private readonly PublicIdentityId _otherPeer = PublicIdentityId.New();

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _events = new FakeEventPublisher();
        _workflow = new SqlitePeerDeletionWorkflow(
            _testDb.ContextFactory,
            _events,
            new FixedTimeProvider(),
            new Percolator.Application.Services.KeyedSemaphoreLockService(),
            NullLogger<SqlitePeerDeletionWorkflow>.Instance);
    }

    [TearDown]
    public void TearDown() => _testDb.Dispose();

    private async Task SeedDirectChannelAsync(Guid ownerGuid, Guid peerGuid, Guid channelId)
    {
        _testDb.DbContext.ChatChannels.Add(new ChatChannelEntity
        {
            Id = channelId,
            Type = 0,
            Name = "dm",
            OwnerIdentityId = ownerGuid,
            RemotePeerId = peerGuid,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastActivityUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.ChatMessages.Add(new ChatMessageEntity
        {
            Id = Guid.NewGuid(),
            ChannelId = channelId,
            AuthorId = peerGuid.ToByteArray(),
            TimestampUnixMs = 1,
            Content = "hello"
        });
        await _testDb.DbContext.SaveChangesAsync();
    }

    private PeerContactEntity Contact(Guid ownerGuid, Guid peerGuid) => new()
    {
        OwnerIdentityId = ownerGuid,
        RemotePeerId = peerGuid,
        TrustLevel = (int)PeerTrustLevel.Tofu,
        State = (int)ContactState.Active,
        CreatedAtUtc = DateTimeOffset.UtcNow,
        UpdatedAtUtc = DateTimeOffset.UtcNow
    };

    [Test]
    public async Task DeletePeer_ShredsChannelMessagesContactAndWireState_ButRetainsKeyPins()
    {
        var ownerGuid = _owner.Value;
        var peerGuid = _peer.Value;
        var channelId = Guid.NewGuid();
        var otherChannelId = Guid.NewGuid();

        await SeedDirectChannelAsync(ownerGuid, peerGuid, channelId);
        await SeedDirectChannelAsync(ownerGuid, _otherPeer.Value, otherChannelId);

        _testDb.DbContext.PeerContacts.Add(Contact(ownerGuid, peerGuid));
        _testDb.DbContext.PeerContacts.Add(Contact(ownerGuid, _otherPeer.Value));
        _testDb.DbContext.PeerIdentityKeyPins.Add(new PeerIdentityKeyPinEntity
        {
            OwnerIdentityId = ownerGuid,
            PeerIdentityId = peerGuid,
            IdentityPublicKey = new byte[32],
            PinnedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.VaultRatchetSessions.Add(new VaultRatchetSessionEntity
        {
            OwnerIdentityId = ownerGuid,
            OwnerDeviceId = 1,
            RemotePeerId = peerGuid,
            RemoteDeviceId = 1,
            RelayIdentityId = Guid.NewGuid(),
            RecordBytes = new byte[] { 1 },
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.VaultPendingHandshakes.Add(new VaultPendingHandshakeEntity
        {
            RecipientIdentityId = ownerGuid,
            RelayIdentityId = Guid.NewGuid(),
            SenderIdentityId = peerGuid,
            EnvelopePayload = new byte[] { 1 },
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        _testDb.DbContext.PeerMailboxRouting.Add(new PeerMailboxRoutingEntity
        {
            OwnerIdentityId = ownerGuid,
            PeerId = peerGuid,
            RelayIdentityId = Guid.NewGuid(),
            RelayEndpoint = "percolator://x:5101",
            DeliveryToken = new byte[] { 1 },
            LastObservedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        await _testDb.DbContext.SaveChangesAsync();

        var result = await _workflow.DeletePeerAsync(_owner, _peer);

        result.IsSuccess.Should().BeTrue();

        await using var db = _testDb.CreateNewContext();
        (await db.ChatChannels.CountAsync()).Should().Be(1, "only the deleted peer's channel is shredded");
        (await db.ChatMessages.CountAsync()).Should().Be(1);
        (await db.PeerContacts.CountAsync(c => c.RemotePeerId == peerGuid)).Should().Be(0);
        (await db.PeerContacts.CountAsync(c => c.RemotePeerId == _otherPeer.Value)).Should().Be(1,
            "other contacts survive");
        (await db.PeerIdentityKeyPins.CountAsync(p => p.PeerIdentityId == peerGuid)).Should().Be(1,
            "identity pins are retained for re-add detection (Signal IdentityTable convention)");
        (await db.VaultRatchetSessions.CountAsync()).Should().Be(0);
        (await db.VaultPendingHandshakes.CountAsync()).Should().Be(0);
        (await db.PeerMailboxRouting.CountAsync()).Should().Be(0);

        var deleted = _events.PublishedEvents.Should().ContainSingle().Which.Should()
            .BeOfType<PeerContactDeletedEvent>().Which;
        deleted.OwnerIdentityId.Should().Be(_owner);
        deleted.RemotePeerId.Should().Be(_peer);
        deleted.DeletedChannelIds.Should().Contain(ChannelId.FromGuid(channelId));
    }

    [Test]
    public async Task BlockPeer_UpsertsContactToBlocked_AndShredsActiveState()
    {
        var ownerGuid = _owner.Value;
        var peerGuid = _peer.Value;
        var channelId = Guid.NewGuid();

        await SeedDirectChannelAsync(ownerGuid, peerGuid, channelId);
        _testDb.DbContext.PeerContacts.Add(Contact(ownerGuid, peerGuid));
        _testDb.DbContext.VaultRatchetSessions.Add(new VaultRatchetSessionEntity
        {
            OwnerIdentityId = ownerGuid,
            OwnerDeviceId = 1,
            RemotePeerId = peerGuid,
            RemoteDeviceId = 1,
            RelayIdentityId = Guid.NewGuid(),
            RecordBytes = new byte[] { 1 },
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        await _testDb.DbContext.SaveChangesAsync();

        var result = await _workflow.BlockPeerAsync(_owner, _peer);

        result.IsSuccess.Should().BeTrue();

        await using var db = _testDb.CreateNewContext();
        var contact = await db.PeerContacts.SingleAsync(c => c.RemotePeerId == peerGuid);
        contact.TrustLevel.Should().Be((int)PeerTrustLevel.Blocked);
        contact.State.Should().Be((int)ContactState.Rejected);
        (await db.ChatChannels.CountAsync()).Should().Be(0,
            "wire-indistinguishable: the block removes the channel like a delete");
        (await db.VaultRatchetSessions.CountAsync()).Should().Be(0);

        _events.PublishedEvents.Should().ContainSingle()
            .Which.Should().BeOfType<PeerContactDeletedEvent>()
            .Which.RemotePeerId.Should().Be(_peer);
    }

    [Test]
    public async Task BlockPeer_WithoutExistingContact_CreatesBlockedRow()
    {
        var result = await _workflow.BlockPeerAsync(_owner, _peer);

        result.IsSuccess.Should().BeTrue();

        await using var db = _testDb.CreateNewContext();
        var contact = await db.PeerContacts.SingleAsync();
        contact.TrustLevel.Should().Be((int)PeerTrustLevel.Blocked);
        contact.State.Should().Be((int)ContactState.Rejected);
    }

    [Test]
    public async Task ClearChannelHistory_DeletesMessagesAndPayloads_PublishesEvent()
    {
        var channelId = Guid.NewGuid();
        await SeedDirectChannelAsync(_owner.Value, _peer.Value, channelId);
        _testDb.DbContext.ChatChannelPayloads.Add(new ChatChannelPayloadEntity
        {
            Id = Guid.NewGuid(),
            ChannelId = channelId,
            AuthorId = _peer.Value,
            AuthorDeviceId = 1,
            EncryptedPayload = new byte[] { 1 },
            SentAtUtc = DateTimeOffset.UtcNow
        });
        await _testDb.DbContext.SaveChangesAsync();

        var result = await _workflow.ClearChannelHistoryAsync(_owner, ChannelId.FromGuid(channelId));

        result.IsSuccess.Should().BeTrue();

        await using var db = _testDb.CreateNewContext();
        (await db.ChatMessages.CountAsync()).Should().Be(0);
        (await db.ChatChannelPayloads.CountAsync()).Should().Be(0);
        (await db.ChatChannels.CountAsync()).Should().Be(1, "the channel itself survives a history clear");

        var cleared = _events.PublishedEvents.Should().ContainSingle().Which.Should()
            .BeOfType<ChannelHistoryClearedEvent>().Which;
        cleared.OwnerIdentityId.Should().Be(_owner);
        cleared.ChannelId.Should().Be(ChannelId.FromGuid(channelId));
    }

    [Test]
    public async Task ClearChannelHistory_WhenNotOwned_ReturnsFailure()
    {
        var channelId = Guid.NewGuid();
        await SeedDirectChannelAsync(_otherPeer.Value, _peer.Value, channelId);

        var result = await _workflow.ClearChannelHistoryAsync(_owner, ChannelId.FromGuid(channelId));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("CHANNEL_NOT_OWNED");

        await using var db = _testDb.CreateNewContext();
        (await db.ChatMessages.CountAsync()).Should().Be(1, "a foreign channel's messages are untouched");
    }
}
