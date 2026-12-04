namespace Percolator.Infrastructure.Tests.Plugins.Chat;

using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public sealed class SqlGroupMemberQueryServiceTests
{
    [Test]
    public async Task GetGroupMembersAsync_ProjectsAllMembershipStatesWithDomainTypes()
    {
        using var testDb = new SqliteTestDb();
        var sut = new SqlGroupMemberQueryService(testDb.ContextFactory);

        var channelId = ChannelId.New();
        var activeId = Domain.Identities.PublicIdentityId.New();
        var invitedId = Domain.Identities.PublicIdentityId.New();
        var declinedId = Domain.Identities.PublicIdentityId.New();
        var expiredId = Domain.Identities.PublicIdentityId.New();
        var inviterId = Domain.Identities.PublicIdentityId.New();
        var stateChanged = DateTimeOffset.UtcNow;

        testDb.DbContext.ChatChannels.Add(new ChatChannelEntity
        {
            Id = channelId.Value,
            Type = 1,
            Name = "Team Alpha",
            CreatedAtUtc = stateChanged,
            LastActivityUtc = stateChanged
        });

        testDb.DbContext.ChatChannelMembers.AddRange(
            new ChatChannelMemberEntity
            {
                ChannelId = channelId.Value,
                MemberIdentityId = activeId.Value,
                Role = (int)ChannelRole.Admin,
                MembershipStatus = 0,
                JoinedAtEpoch = 3,
                StateChangedAtUtc = stateChanged
            },
            new ChatChannelMemberEntity
            {
                ChannelId = channelId.Value,
                MemberIdentityId = invitedId.Value,
                Role = (int)ChannelRole.Member,
                MembershipStatus = 1,
                InvitedByIdentityId = inviterId.Value,
                StateChangedAtUtc = stateChanged
            },
            new ChatChannelMemberEntity
            {
                ChannelId = channelId.Value,
                MemberIdentityId = declinedId.Value,
                Role = (int)ChannelRole.Member,
                MembershipStatus = 2,
                StateChangedAtUtc = stateChanged
            },
            new ChatChannelMemberEntity
            {
                ChannelId = channelId.Value,
                MemberIdentityId = expiredId.Value,
                Role = (int)ChannelRole.Member,
                MembershipStatus = 3,
                StateChangedAtUtc = stateChanged
            });
        await testDb.DbContext.SaveChangesAsync();

        var members = await sut.GetGroupMembersAsync(channelId);

        members.Should().HaveCount(4);

        var active = members.Single(m => m.MemberId == activeId);
        active.Role.Should().Be(ChannelRole.Admin);
        active.State.Should().BeOfType<MembershipState.Active>();
        ((MembershipState.Active)active.State).JoinedAtEpoch.Should().Be(new EpochNumber(3));

        var invited = members.Single(m => m.MemberId == invitedId);
        invited.State.Should().BeOfType<MembershipState.Invited>();
        ((MembershipState.Invited)invited.State).InvitedBy.Should().Be(inviterId);

        members.Single(m => m.MemberId == declinedId).State.Should().BeOfType<MembershipState.Declined>();
        members.Single(m => m.MemberId == expiredId).State.Should().BeOfType<MembershipState.Expired>();
    }

    [Test]
    public async Task GetGroupMembersAsync_UnknownChannel_ReturnsEmpty()
    {
        using var testDb = new SqliteTestDb();
        var sut = new SqlGroupMemberQueryService(testDb.ContextFactory);

        var members = await sut.GetGroupMembersAsync(ChannelId.New());

        members.Should().BeEmpty();
    }

    [Test]
    public async Task GetGroupMembersAsync_DoesNotLeakMembersFromOtherChannels()
    {
        using var testDb = new SqliteTestDb();
        var sut = new SqlGroupMemberQueryService(testDb.ContextFactory);

        var targetChannelId = ChannelId.New();
        var otherChannelId = ChannelId.New();
        var targetMemberId = Domain.Identities.PublicIdentityId.New();
        var otherMemberId = Domain.Identities.PublicIdentityId.New();

        foreach (var cid in new[] { targetChannelId, otherChannelId })
        {
            testDb.DbContext.ChatChannels.Add(new ChatChannelEntity
            {
                Id = cid.Value,
                Type = 1,
                Name = "Group",
                CreatedAtUtc = DateTimeOffset.UtcNow,
                LastActivityUtc = DateTimeOffset.UtcNow
            });
        }

        testDb.DbContext.ChatChannelMembers.AddRange(
            new ChatChannelMemberEntity
            {
                ChannelId = targetChannelId.Value,
                MemberIdentityId = targetMemberId.Value,
                Role = (int)ChannelRole.Member,
                MembershipStatus = 0,
                JoinedAtEpoch = 0,
                StateChangedAtUtc = DateTimeOffset.UtcNow
            },
            new ChatChannelMemberEntity
            {
                ChannelId = otherChannelId.Value,
                MemberIdentityId = otherMemberId.Value,
                Role = (int)ChannelRole.Member,
                MembershipStatus = 0,
                JoinedAtEpoch = 0,
                StateChangedAtUtc = DateTimeOffset.UtcNow
            });
        await testDb.DbContext.SaveChangesAsync();

        var members = await sut.GetGroupMembersAsync(targetChannelId);

        members.Should().ContainSingle();
        members[0].MemberId.Should().Be(targetMemberId);
    }
}
