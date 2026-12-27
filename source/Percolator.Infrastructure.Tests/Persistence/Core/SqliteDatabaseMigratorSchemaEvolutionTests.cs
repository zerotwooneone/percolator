using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Security;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Infrastructure.Tests.Persistence.Core;

[TestFixture]
public sealed class SqliteDatabaseMigratorSchemaEvolutionTests
{
    private sealed class FixedTimeProvider : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 4, 1, 12, 0, 0, TimeSpan.Zero);
        public long UtcNowUnixMs => UtcNow.ToUnixTimeMilliseconds();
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

    private sealed class PathDbFactory : IDbContextFactory<PercolatorDbContext>
    {
        private readonly DbContextOptions<PercolatorDbContext> _options;
        public PathDbFactory(DbContextOptions<PercolatorDbContext> options) => _options = options;
        public PercolatorDbContext CreateDbContext() => new(_options);
        public Task<PercolatorDbContext> CreateDbContextAsync(CancellationToken ct = default)
            => Task.FromResult(new PercolatorDbContext(_options));
    }

    [Test]
    public async Task MigrateAsync_EvolvesLegacySchema_AndSupportsAllRepositories()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"percolator_mig_{Guid.NewGuid():N}.db");
        try
        {
            await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE "identity_profiles" (
                        "id" TEXT NOT NULL PRIMARY KEY,
                        "display_name" TEXT NOT NULL,
                        "role" INTEGER NOT NULL,
                        "state" INTEGER NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "disabled_at_utc" TEXT NULL
                    );
                    CREATE TABLE "chat_channels" (
                        "id" TEXT NOT NULL PRIMARY KEY,
                        "type" INTEGER NOT NULL,
                        "name" TEXT NOT NULL,
                        "owner_identity_id" TEXT NULL,
                        "remote_peer_id" TEXT NULL,
                        "current_epoch" INTEGER NOT NULL,
                        "created_at_utc" TEXT NOT NULL,
                        "last_activity_utc" TEXT NOT NULL,
                        "status" INTEGER NOT NULL,
                        "relay_endpoint" TEXT NULL,
                        "disappearing_message_timer_seconds" INTEGER NULL
                    );
                    CREATE TABLE "chat_channel_members" (
                        "channel_id" TEXT NOT NULL,
                        "member_identity_id" TEXT NOT NULL,
                        "role" INTEGER NOT NULL,
                        "membership_status" INTEGER NOT NULL,
                        "joined_at_epoch" INTEGER NULL,
                        "invited_by_identity_id" TEXT NULL,
                        "state_changed_at_utc" TEXT NOT NULL,
                        PRIMARY KEY ("channel_id", "member_identity_id")
                    );
                    CREATE TABLE "relay_ledger_epochs" (
                        "ChannelId" TEXT NOT NULL PRIMARY KEY,
                        "EncryptedRosterBlob" BLOB NOT NULL
                    );
                    CREATE TABLE "peer_profiles" (
                        "PeerId" TEXT NOT NULL PRIMARY KEY,
                        "DisplayName" TEXT NOT NULL,
                        "StatusBio" TEXT NULL,
                        "AvatarReferenceJson" TEXT NULL,
                        "Revision" INTEGER NOT NULL,
                        "UpdatedAtUtc" TEXT NOT NULL
                    );
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            var options = new DbContextOptionsBuilder<PercolatorDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
            var factory = new PathDbFactory(options);

            await using (var db = factory.CreateDbContext())
            {
                var migrator = new SqliteDatabaseMigrator(db, NullLogger<SqliteDatabaseMigrator>.Instance);
                var migRes = await migrator.MigrateAsync(null!);
                migRes.IsSuccess.Should().BeTrue(migRes.Error.Description);
            }

            var time = new FixedTimeProvider();
            var crypto = new SignalCryptoEngine(new CryptographyOptions());
            var ownerId = PublicIdentityId.New();
            var peerId = PublicIdentityId.New();
            var channelId = ChannelId.New();

            var idRepo = new SqliteIdentityProfileRepository(factory);
            var idProfile = IdentityProfile.Create(ownerId, "Alice", IdentityRole.UserPersona, time).Value!;
            await idRepo.SaveAsync(idProfile);
            (await idRepo.GetByIdAsync(ownerId))!.ProfileRevision.Should().Be(1);

            var chanRepo = new SqliteChannelRepository(factory);
            var group = GroupChannel.CreateGenesis(channelId, ownerId, "Core", time).Value!;
            await chanRepo.SaveGroupAsync(group);
            (await chanRepo.GetGroupByIdAsync(channelId)).Should().NotBeNull();

            var ledgerRepo = new SqliteRelayLedgerRepository(factory);
            var ledger = RelayGroupLedger.CreateGenesis(
                channelId, ownerId,
                EncryptedFieldBytes.FromSpan(new byte[284]),
                EncryptedFieldBytes.FromSpan(new byte[33]),
                null,
                Array.Empty<(UuidCiphertextBytes, ChannelRole)>(),
                ZkGroupPublicParams.FromSpan(new byte[64]),
                ZkPresentationBytes.FromSpan(new byte[65]),
                ServerSecretParamsBytes.FromSpan(new byte[64]),
                new StubZkVerifier(),
                time).Value!;
            await ledgerRepo.SaveAsync(ledger);
            (await ledgerRepo.GetByChannelIdAsync(channelId)).Should().NotBeNull();

            var peerProfileRepo = new SqlitePeerProfileRepository(factory);
            await peerProfileRepo.SaveAsync(new PeerProfileRecord(ownerId, peerId, "Bob", null, null, 1, time.UtcNow));
            (await peerProfileRepo.GetByPeerIdAsync(ownerId, peerId)).Should().NotBeNull();

            var pinStore = new SqlitePeerIdentityKeyPinStore(factory);
            var (_, pub) = crypto.GenerateEphemeralKeyPair();
            var outcome = await pinStore.VerifyOrPinAsync(ownerId, peerId, IdentityKey.FromSpan(pub.Span), time.UtcNow);
            outcome.Should().Be(IdentityPinOutcome.PinnedFirstUse);
        }
        finally
        {
            if (File.Exists(dbPath))
            {
                try { File.Delete(dbPath); } catch { }
            }
        }
    }
}
