namespace Percolator.Infrastructure.Tests.Persistence.Contacts;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public class SqliteChannelRepositoryTests
{
    private SqliteTestDb _testDb = null!;
    private SqliteChannelRepository _repository = null!;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repository = new SqliteChannelRepository(_testDb.ContextFactory);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    [Test]
    public async Task SaveChannel_PersistsParticipants()
    {
        // Arrange
        var channelId = ChannelId.New();
        var adminId = Domain.Identities.PublicIdentityId.New();
        var memberId = Domain.Identities.PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;

        var activeState = new MembershipState.Active(EpochNumber.Genesis, now);
        var members = new List<ChannelMember>
        {
            new ChannelMember(adminId, ChannelRole.Admin, activeState),
            new ChannelMember(memberId, ChannelRole.Member, activeState)
        };

        var group = GroupChannel.Rehydrate(
            channelId,
            "General Chat",
            EpochNumber.Genesis,
            now,
            now,
            members);

        // Act - Save group channel
        await _repository.SaveGroupAsync(group);

        // Assert - Reload through factory-created contexts
        var newRepo = new SqliteChannelRepository(_testDb.ContextFactory);
        var loaded = await newRepo.GetGroupByIdAsync(channelId);

        loaded.Should().NotBeNull();
        loaded!.Id.Should().Be(channelId);
        loaded.Name.Should().Be("General Chat");
        loaded.Members.Should().HaveCount(2);
        loaded.Members.Should().Contain(m => m.Id == adminId && m.Role == ChannelRole.Admin);
        loaded.Members.Should().Contain(m => m.Id == memberId && m.Role == ChannelRole.Member);

        // Assert - Query all groups for member
        var groups = await newRepo.GetAllGroupsForOwnerAsync(memberId);
        groups.Should().ContainSingle(g => g.Id == channelId);
    }

    [Test]
    public async Task SaveDirectAsync_PersistsDirectChannelAndPayloads()
    {
        // Arrange
        var channelId = ChannelId.New();
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var peerId = Domain.Identities.PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;

        var payload = new ChannelPayload(
            PayloadId.New(),
            channelId,
            ownerId,
            DeviceId.Primary,
            new byte[] { 1, 2, 3, 4 },
            now);

        var direct = DirectChannel.Rehydrate(
            channelId,
            ownerId,
            peerId,
            now,
            now,
            new[] { payload });

        // Act
        await _repository.SaveDirectAsync(direct);

        // Assert - Reload
        var newRepo = new SqliteChannelRepository(_testDb.ContextFactory);
        var loaded = await newRepo.GetDirectByIdAsync(channelId);

        loaded.Should().NotBeNull();
        loaded!.OwnerIdentityId.Should().Be(ownerId);
        loaded.RemotePeerId.Should().Be(peerId);
        loaded.Payloads.Should().ContainSingle(p => p.Id == payload.Id);
    }

    [Test]
    public async Task SaveDirectAsync_ConcurrentSaves_SameChannelId_Converge()
    {
        // Two simultaneous saves of the same deterministic ChannelId — whichever
        // loses the insert race retries once through the update branch (REPO-010).
        var channelId = ChannelId.New();
        var ownerId = Domain.Identities.PublicIdentityId.New();
        var peerId = Domain.Identities.PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;

        var direct = DirectChannel.Rehydrate(
            channelId,
            ownerId,
            peerId,
            now,
            now,
            Array.Empty<ChannelPayload>());

        var secondRepo = new SqliteChannelRepository(_testDb.ContextFactory);
        await Task.WhenAll(
            _repository.SaveDirectAsync(direct),
            secondRepo.SaveDirectAsync(direct));

        var loaded = await _repository.GetDirectByIdAsync(channelId);
        loaded.Should().NotBeNull();
        loaded!.Id.Should().Be(channelId);
        loaded.RemotePeerId.Should().Be(peerId);
    }

    [Test]
    public async Task SaveGroupAsync_InviteMember_RoundTrip_PreservesAvatar()
    {
        var channelId = ChannelId.New();
        var adminId = Domain.Identities.PublicIdentityId.New();
        var inviteeId = Domain.Identities.PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;
        var serializedRef = System.Linq.Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        var avatar = new GroupAvatarState.Custom(new EncryptedGroupAvatar(serializedRef, 12, "image/png", 32, 32));
        var group = GroupChannel.Rehydrate(
            channelId,
            "General",
            EpochNumber.Genesis,
            now,
            now,
            new[] { new ChannelMember(adminId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, now)) },
            avatar: avatar);
        await _repository.SaveGroupAsync(group);

        // The invite commit reloads the aggregate, mutates it, and re-saves.
        var loaded = await _repository.GetGroupByIdAsync(channelId);
        loaded!.InviteMember(adminId, inviteeId, ChannelRole.Member, new FixedTimeProvider { UtcNow = now });
        await _repository.SaveGroupAsync(loaded);

        var profile = await new SqlGroupProfileQueryService(_testDb.ContextFactory)
            .GetGroupProfileAsync(channelId);
        profile!.Avatar.Should().BeOfType<GroupAvatarState.Custom>();
        ((GroupAvatarState.Custom)profile.Avatar).Avatar.SerializedReference.Should().Equal(serializedRef);
    }

    private sealed class FixedTimeProvider : Percolator.Domain.Common.IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; }
        public long UtcNowUnixMs => UtcNow.ToUnixTimeMilliseconds();
    }
}
