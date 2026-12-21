using Microsoft.EntityFrameworkCore;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Security;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Infrastructure.Tests.Persistence.Vault;

[TestFixture]
public sealed class SqliteChannelAndRelayLedgerRepositoryTests
{
    private sealed class FixedTimeProvider : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 4, 1, 12, 0, 0, TimeSpan.Zero);
        public long UtcNowUnixMs => UtcNow.ToUnixTimeMilliseconds();
    }

    private sealed class TestDbFactory : IDbContextFactory<PercolatorDbContext>, IDisposable
    {
        private readonly string _dbPath;
        private readonly DbContextOptions<PercolatorDbContext> _options;

        public TestDbFactory()
        {
            _dbPath = Path.Combine(Path.GetTempPath(), $"percolator_test_{Guid.NewGuid():N}.db");
            _options = new DbContextOptionsBuilder<PercolatorDbContext>()
                .UseSqlite($"Data Source={_dbPath}")
                .Options;
            using var db = new PercolatorDbContext(_options);
            db.Database.EnsureCreated();
        }

        public PercolatorDbContext CreateDbContext() => new(_options);
        public Task<PercolatorDbContext> CreateDbContextAsync(CancellationToken ct = default)
            => Task.FromResult(new PercolatorDbContext(_options));

        public void Dispose()
        {
            if (File.Exists(_dbPath))
            {
                try { File.Delete(_dbPath); } catch { }
            }
        }
    }

    private sealed class StubZkVerifier : IZkGroupVerifier
    {
        public DomainResult<UuidCiphertextBytes> VerifyPresentation(
            ZkPresentationBytes presentation, ServerSecretParamsBytes serverSecretParams, ZkGroupPublicParams groupPublicParams, DateTimeOffset utcNow)
            => DomainResult<UuidCiphertextBytes>.Success(
                UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x01, 65).ToArray()));

        public ulong GetDefaultGroupSendEndorsementExpiration(DateTimeOffset utcNow)
            => (ulong)utcNow.AddHours(24).ToUnixTimeSeconds();

        public DomainResult<GroupSendEndorsementsResponseBytes> IssueGroupSendEndorsements(
            ServerSecretParamsBytes serverSecretParams, IReadOnlyList<UuidCiphertextBytes> memberUuidCiphertexts, ulong expirationEpochSeconds)
            => DomainResult<GroupSendEndorsementsResponseBytes>.Success(GroupSendEndorsementsResponseBytes.FromSpan(new byte[32]));

        public bool VerifyGroupSendFullToken(
            GroupSendFullTokenBytes fullToken, IReadOnlyList<PublicIdentityId> recipientAcis, DateTimeOffset utcNow, ServerSecretParamsBytes serverSecretParams)
            => true;
    }

    [Test]
    public async Task SqliteChannelRepository_CredentialRoundTrip_DemotionScrubs_PartialRowThrows()
    {
        using var dbFactory = new TestDbFactory();
        var repo = new SqliteChannelRepository(dbFactory);
        var crypto = new SignalCryptoEngine(new CryptographyOptions());
        var time = new FixedTimeProvider();

        var channelId = ChannelId.New();
        var ownerId = PublicIdentityId.New();
        var memberId = PublicIdentityId.New();
        var (priv, pubRaw) = crypto.GenerateEphemeralKeyPair();
        using var _ = priv;
        var cred = GroupMemberProfileCredential.CreateSigned(
            channelId, memberId, Enumerable.Repeat((byte)0x33, 32).ToArray(),
            IdentityKey.FromSpan(pubRaw.Span), priv.Span, 2, crypto);

        var group = GroupChannel.CreateGenesis(channelId, ownerId, "Core", time, initialInvitees: [memberId]).Value!;
        group.PromotePendingMember(memberId, cred, crypto, time).IsSuccess.Should().BeTrue();
        await repo.SaveGroupAsync(group);

        var loaded = (await repo.GetGroupByIdAsync(channelId))!;
        var loadedMember = loaded.ActiveMembers.Single(m => m.Id == memberId);
        loadedMember.ProfileCredential.Should().NotBeNull();
        loadedMember.ProfileCredential!.ProfileRevision.Should().Be(2);

        // Removal scrubs credential columns to NULL
        loaded.RemoveMember(ownerId, memberId, time).IsSuccess.Should().BeTrue();
        await repo.SaveGroupAsync(loaded);

        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var row = await db.ChatChannelMembers.FirstOrDefaultAsync(m => m.ChannelId == channelId.Value && m.MemberIdentityId == memberId.Value);
            row.Should().BeNull();

            // Corrupt partial credential row on owner throws InvalidOperationException on read
            var ownerRow = await db.ChatChannelMembers.FirstAsync(m => m.ChannelId == channelId.Value && m.MemberIdentityId == ownerId.Value);
            ownerRow.MemberProfileKey = new byte[32];
            ownerRow.MemberProfileRevision = 1;
            await db.SaveChangesAsync();
        }

        Func<Task> act = () => repo.GetGroupByIdAsync(channelId);
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Test]
    public async Task SqliteRelayLedgerRepository_StructuredActiveAndPendingProvenance_RoundTrips()
    {
        using var dbFactory = new TestDbFactory();
        var repo = new SqliteRelayLedgerRepository(dbFactory);
        var time = new FixedTimeProvider();

        var channelId = ChannelId.New();
        var relayId = PublicIdentityId.New();
        var pendingCipher = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)0x02, 65).ToArray());

        var ledger = RelayGroupLedger.CreateGenesis(
            channelId,
            relayId,
            EncryptedFieldBytes.FromSpan(new byte[284]),
            EncryptedFieldBytes.FromSpan(new byte[33]),
            EncryptedFieldBytes.FromSpan(new byte[160]),
            [(pendingCipher, ChannelRole.Member)],
            ZkGroupPublicParams.FromSpan(new byte[64]),
            ZkPresentationBytes.FromSpan(new byte[65]),
            ServerSecretParamsBytes.FromSpan(new byte[64]),
            new StubZkVerifier(),
            time).Value!;

        await repo.SaveAsync(ledger);

        var loaded = (await repo.GetByChannelIdAsync(channelId))!;
        loaded.ActiveMembers.Should().HaveCount(1);
        loaded.PendingMembers.Should().ContainSingle();
        loaded.PendingMembers[pendingCipher].Role.Should().Be(ChannelRole.Member);
        loaded.PendingMembers[pendingCipher].InvitedAtUtc.Should().Be(time.UtcNow);
    }
}
