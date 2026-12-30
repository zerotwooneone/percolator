namespace Percolator.Infrastructure.Tests.Persistence.Repositories;

using System;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using System.IO;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public sealed class SqlitePeerIntroductionConsentRepositoryTests
{
    private SqliteTestDb _db = null!;
    private SqlPeerIntroductionConsentRepository _repo = null!;

    [SetUp]
    public void SetUp()
    {
        _db = new SqliteTestDb();
        _repo = new SqlPeerIntroductionConsentRepository(_db.ContextFactory);
    }

    [TearDown]
    public void TearDown()
    {
        _db.Dispose();
    }

    [Test]
    public async Task AddAsync_And_GetByIdAsync_RehydratesCompleteConsentRecordWithInvitation()
    {
        var requestId = IntroductionConsentId.New();
        var channelId = ChannelId.New();
        var localId = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var candidateId = PublicIdentityId.New();
        var forwardChannelId = ChannelId.New();
        var now = DateTimeOffset.UtcNow;

        var invitation = PeerInvitation.Create(
            remoteId,
            IdentityKey.FromBytes(new byte[32]),
            RelayEndpoint.Create("percolator://relay.example.com:5143").Value!,
            IdentityKey.FromBytes(Enumerable.Repeat((byte)0x09, 32).ToArray())).Value;

        var consent = new PeerIntroductionConsent(
            requestId,
            channelId,
            localId,
            remoteId,
            candidateId,
            "Charlie",
            "Please meet Charlie",
            IntroductionDirection.OutboundRequest,
            IntroductionStatus.Pending,
            now,
            forwardChannelId: forwardChannelId,
            invitation: invitation);

        await _repo.AddAsync(consent);

        // Rehydrate using fresh DbContext to verify SQLite persistence durability
        var freshRepo = new SqlPeerIntroductionConsentRepository(_db.ContextFactory);

        var retrieved = await freshRepo.GetByIdAsync(requestId);
        retrieved.Should().NotBeNull();
        retrieved!.RequestId.Should().Be(requestId);
        retrieved.ChannelId.Should().Be(channelId);
        retrieved.LocalIdentityId.Should().Be(localId);
        retrieved.RemotePeerId.Should().Be(remoteId);
        retrieved.CandidatePeerId.Should().Be(candidateId);
        retrieved.CandidateDisplayName.Should().Be("Charlie");
        retrieved.Note.Should().Be("Please meet Charlie");
        retrieved.Direction.Should().Be(IntroductionDirection.OutboundRequest);
        retrieved.Status.Should().Be(IntroductionStatus.Pending);
        retrieved.ForwardChannelId.Should().Be(forwardChannelId);
        retrieved.Invitation.Should().NotBeNull();
        retrieved.Invitation!.InviterIdentityId.Should().Be(remoteId);
        retrieved.Invitation.RelayEndpoint.Value.Should().Be("percolator://relay.example.com:5143");
    }

    [Test]
    public async Task UpdateAsync_StateTransition_Allowed_PersistsToSqlite()
    {
        var requestId = IntroductionConsentId.New();
        var channelId = ChannelId.New();
        var localId = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var candidateId = PublicIdentityId.New();
        var createdAt = DateTimeOffset.UtcNow.AddMinutes(-5);

        var consent = new PeerIntroductionConsent(
            requestId,
            channelId,
            localId,
            remoteId,
            candidateId,
            "Charlie",
            null,
            IntroductionDirection.InboundRequest,
            IntroductionStatus.Pending,
            createdAt);

        await _repo.AddAsync(consent);

        var invitation = PeerInvitation.Create(
            localId,
            IdentityKey.FromBytes(new byte[32]),
            RelayEndpoint.Create("percolator://relay.example.com:5143").Value!,
            IdentityKey.FromBytes(Enumerable.Repeat((byte)0x09, 32).ToArray())).Value;

        var respondedAt = DateTimeOffset.UtcNow;
        consent.Allow(invitation, respondedAt).IsSuccess.Should().BeTrue();

        await _repo.UpdateAsync(consent);

        // Verify across DbContext boundary
        var freshRepo = new SqlPeerIntroductionConsentRepository(_db.ContextFactory);

        var retrieved = await freshRepo.GetByIdAsync(requestId);
        retrieved.Should().NotBeNull();
        retrieved!.Status.Should().Be(IntroductionStatus.Allowed);
        retrieved.Invitation.Should().NotBeNull();
        retrieved.Invitation!.InviterIdentityId.Should().Be(localId);
        retrieved.RespondedAtUtc.Should().NotBeNull();
    }

    [Test]
    public async Task UpdateAsync_StateTransition_Declined_PersistsToSqlite()
    {
        var requestId = IntroductionConsentId.New();
        var channelId = ChannelId.New();
        var localId = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var candidateId = PublicIdentityId.New();
        var createdAt = DateTimeOffset.UtcNow.AddMinutes(-10);

        var consent = new PeerIntroductionConsent(
            requestId,
            channelId,
            localId,
            remoteId,
            candidateId,
            "Charlie",
            null,
            IntroductionDirection.InboundRequest,
            IntroductionStatus.Pending,
            createdAt);

        await _repo.AddAsync(consent);

        var respondedAt = DateTimeOffset.UtcNow;
        consent.Decline("Too busy", respondedAt).IsSuccess.Should().BeTrue();

        await _repo.UpdateAsync(consent);

        var freshRepo = new SqlPeerIntroductionConsentRepository(_db.ContextFactory);

        var retrieved = await freshRepo.GetByIdAsync(requestId);
        retrieved.Should().NotBeNull();
        retrieved!.Status.Should().Be(IntroductionStatus.Declined);
        retrieved.DeclineReason.Should().Be("Too busy");
        retrieved.Invitation.Should().BeNull();
    }

    [Test]
    public async Task GetPendingInboundRequestsAsync_FiltersByLocalIdentityAndPendingStatus()
    {
        var localId1 = PublicIdentityId.New();
        var localId2 = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var candidateId = PublicIdentityId.New();

        // 1. Pending Inbound for localId1 -> Match
        var consent1 = new PeerIntroductionConsent(
            IntroductionConsentId.New(), ChannelId.New(), localId1, remoteId, candidateId, "Charlie", null,
            IntroductionDirection.InboundRequest, IntroductionStatus.Pending, DateTimeOffset.UtcNow.AddMinutes(-3));

        // 2. Allowed Inbound for localId1 -> No match (not pending)
        var consent2 = new PeerIntroductionConsent(
            IntroductionConsentId.New(), ChannelId.New(), localId1, remoteId, candidateId, "Charlie", null,
            IntroductionDirection.InboundRequest, IntroductionStatus.Allowed, DateTimeOffset.UtcNow.AddMinutes(-2));

        // 3. Pending Outbound for localId1 -> No match (outbound)
        var consent3 = new PeerIntroductionConsent(
            IntroductionConsentId.New(), ChannelId.New(), localId1, remoteId, candidateId, "Charlie", null,
            IntroductionDirection.OutboundRequest, IntroductionStatus.Pending, DateTimeOffset.UtcNow.AddMinutes(-1));

        // 4. Pending Inbound for localId2 -> No match (different owner)
        var consent4 = new PeerIntroductionConsent(
            IntroductionConsentId.New(), ChannelId.New(), localId2, remoteId, candidateId, "Charlie", null,
            IntroductionDirection.InboundRequest, IntroductionStatus.Pending, DateTimeOffset.UtcNow);

        await _repo.AddAsync(consent1);
        await _repo.AddAsync(consent2);
        await _repo.AddAsync(consent3);
        await _repo.AddAsync(consent4);

        var results = await _repo.GetPendingInboundRequestsAsync(localId1);
        results.Should().ContainSingle(c => c.RequestId == consent1.RequestId);
    }

    [Test]
    public async Task GetAllAsync_ReturnsAllRecordsForOwner_SortedByCreatedAt()
    {
        var localId = PublicIdentityId.New();
        var otherId = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var candidateId = PublicIdentityId.New();

        var consent1 = new PeerIntroductionConsent(
            IntroductionConsentId.New(), ChannelId.New(), localId, remoteId, candidateId, "Alice", null,
            IntroductionDirection.InboundRequest, IntroductionStatus.Pending, DateTimeOffset.UtcNow.AddHours(-2));

        var consent2 = new PeerIntroductionConsent(
            IntroductionConsentId.New(), ChannelId.New(), localId, remoteId, candidateId, "Bob", null,
            IntroductionDirection.OutboundRequest, IntroductionStatus.Allowed, DateTimeOffset.UtcNow.AddHours(-1));

        var consentOther = new PeerIntroductionConsent(
            IntroductionConsentId.New(), ChannelId.New(), otherId, remoteId, candidateId, "Charlie", null,
            IntroductionDirection.InboundRequest, IntroductionStatus.Pending, DateTimeOffset.UtcNow);

        await _repo.AddAsync(consent1);
        await _repo.AddAsync(consent2);
        await _repo.AddAsync(consentOther);

        var results = await _repo.GetAllAsync(localId);
        results.Should().HaveCount(2);
        results[0].RequestId.Should().Be(consent2.RequestId);
        results[1].RequestId.Should().Be(consent1.RequestId);
    }

    [Test]
    public async Task GetByIdAsync_CorruptInvitationData_ThrowsInvalidDataException()
    {
        // REPO-011 fail-closed: a corrupt invitation_data blob must throw rather
        // than silently collapsing to Invitation == null.
        var requestId = IntroductionConsentId.New();

        await using (var db = await _db.ContextFactory.CreateDbContextAsync())
        {
            db.PeerIntroductionConsents.Add(new PeerIntroductionConsentEntity
            {
                RequestId = requestId.Value,
                ChannelId = ChannelId.New().Value,
                LocalIdentityId = PublicIdentityId.New().ToByteArray(),
                RemotePeerId = PublicIdentityId.New().ToByteArray(),
                CandidatePeerId = PublicIdentityId.New().ToByteArray(),
                CandidateDisplayName = "Charlie",
                Direction = (byte)IntroductionDirection.InboundRequest,
                Status = (byte)IntroductionStatus.Pending,
                // Proto-valid but domain-invalid: inviter_identity_id is 1 byte, not 16.
                InvitationData = new byte[] { 0x0A, 0x01, 0x01 },
                CreatedAtUnixMs = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
            await db.SaveChangesAsync();
        }

        var act = async () => await _repo.GetByIdAsync(requestId);
        await act.Should().ThrowAsync<InvalidDataException>();
    }
}
