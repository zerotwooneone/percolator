namespace Percolator.Infrastructure.Tests.Persistence;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using Percolator.Apps.Chat.Features.GroupInvitations;
using System.Security.Cryptography;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

[TestFixture]
public class SqlGroupInvitationRepositoryTests
{
    private SqliteTestDb _testDb = null!;
    private SqlGroupInvitationRepository _repository = null!;
    private readonly PublicIdentityId _recipientId = PublicIdentityId.New();

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repository = new SqlGroupInvitationRepository(_testDb.ContextFactory);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    private PendingGroupInvitation CreateInvitation(
        IReadOnlyList<PublicIdentityId>? initialMembers,
        ulong expiresAtUnixMs = 999_999_999_999)
    {
        return new PendingGroupInvitation(
            _recipientId,
            new InvitationId($"inv-{Guid.NewGuid():N}"),
            ChannelId.New(),
            "Test Group",
            PublicIdentityId.New(),
            "percolator://relay.example.test:5001",
            expiresAtUnixMs,
            IdentityKey.FromBytes(RandomNumberGenerator.GetBytes(32)),
            initialMembers: initialMembers,
            groupMasterKey: Enumerable.Repeat((byte)0x11, 32).ToArray(),
            zkGroupPublicParams: Enumerable.Repeat((byte)0x22, 64).ToArray(),
            revision: 3);
    }

    [Test]
    public async Task AddAndLoad_PreservesInitialMembersInOrder()
    {
        var member1 = PublicIdentityId.New();
        var member2 = PublicIdentityId.New();
        var member3 = PublicIdentityId.New();
        var invitation = CreateInvitation(new List<PublicIdentityId> { member1, member2, member3 });

        await _repository.AddAsync(invitation);

        var newRepo = new SqlGroupInvitationRepository(_testDb.ContextFactory);
        var loaded = await newRepo.GetByIdAsync(_recipientId, invitation.InvitationId);

        loaded.Should().NotBeNull();
        loaded!.InitialMembers.Should().NotBeNull();
        loaded.InitialMembers.Should().Equal(member1, member2, member3);
        loaded.GroupMasterKey.Should().NotBeNull();
        loaded.ZkGroupPublicParams.Should().NotBeNull();
        loaded.Revision.Should().Be(3u);
    }

    [Test]
    public async Task AddAndLoad_WithoutInitialMembers_ReturnsNullMembers()
    {
        var invitation = CreateInvitation(null);

        await _repository.AddAsync(invitation);

        var loaded = await _repository.GetByIdAsync(_recipientId, invitation.InvitationId);

        loaded.Should().NotBeNull();
        loaded!.InitialMembers.Should().BeNull();
    }

    [Test]
    public async Task GetAllPendingAsync_ReturnsPendingInvitationsWithMembers()
    {
        var member = PublicIdentityId.New();
        var pending = CreateInvitation(new List<PublicIdentityId> { member });
        await _repository.AddAsync(pending);

        var accepted = CreateInvitation(null);
        accepted.Accept(1);
        await _repository.AddAsync(accepted);

        var all = await _repository.GetAllPendingAsync();

        all.Should().HaveCount(1);
        all[0].InvitationId.Should().Be(pending.InvitationId);
        all[0].InitialMembers.Should().Equal(member);
    }

    [Test]
    public async Task PurgeExpiredAsync_RemovesInvitationsAndTheirMemberRows()
    {
        var member = PublicIdentityId.New();
        var expired = CreateInvitation(new List<PublicIdentityId> { member }, expiresAtUnixMs: 100);
        var fresh = CreateInvitation(new List<PublicIdentityId> { PublicIdentityId.New() }, expiresAtUnixMs: 999_999_999_999);
        await _repository.AddAsync(expired);
        await _repository.AddAsync(fresh);

        var purged = await _repository.PurgeExpiredAsync(1000);

        purged.Should().Be(1);

        // Member rows for the expired invitation must not be orphaned.
        await using var db = _testDb.CreateNewContext();
        var orphanCount = await db.ChatGroupInvitationMembers
            .CountAsync(m => m.InvitationId == expired.InvitationId.Value);
        orphanCount.Should().Be(0);

        var survivingMembers = await db.ChatGroupInvitationMembers
            .CountAsync(m => m.InvitationId == fresh.InvitationId.Value);
        survivingMembers.Should().Be(1);

        (await _repository.GetByIdAsync(_recipientId, expired.InvitationId)).Should().BeNull();
        (await _repository.GetByIdAsync(_recipientId, fresh.InvitationId)).Should().NotBeNull();
    }

    [Test]
    public async Task UpdateAsync_PreservesInitialMembers()
    {
        var member = PublicIdentityId.New();
        var invitation = CreateInvitation(new List<PublicIdentityId> { member });
        await _repository.AddAsync(invitation);

        invitation.Accept(500);
        await _repository.UpdateAsync(invitation);

        var loaded = await _repository.GetByIdAsync(_recipientId, invitation.InvitationId);
        loaded.Should().NotBeNull();
        loaded!.Status.Should().Be(GroupInvitationStatus.Accepted);
        loaded.InitialMembers.Should().Equal(member);
    }
}
