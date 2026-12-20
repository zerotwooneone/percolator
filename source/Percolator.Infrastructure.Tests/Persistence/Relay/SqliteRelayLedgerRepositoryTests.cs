using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Repositories;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Infrastructure.Tests.Persistence.Relay;

[TestFixture]
public class SqliteRelayLedgerRepositoryTests
{
    private sealed class StubVerifier : Domain.Delivery.Ports.IZkGroupVerifier
    {
        public DomainResult<UuidCiphertextBytes> VerifyPresentation(
            ZkPresentationBytes presentation, ServerSecretParamsBytes serverSecretParams, ZkGroupPublicParams groupPublicParams, DateTimeOffset utcNow) =>
            DomainResult<UuidCiphertextBytes>.Success(UuidCiphertextBytes.FromSpan(presentation.Span[..65]));
        public ulong GetDefaultGroupSendEndorsementExpiration(DateTimeOffset utcNow) => 1000;
        public DomainResult<GroupSendEndorsementsResponseBytes> IssueGroupSendEndorsements(
            ServerSecretParamsBytes serverSecretParams, IReadOnlyList<UuidCiphertextBytes> memberUuidCiphertexts, ulong expirationEpochSeconds) =>
            DomainResult<GroupSendEndorsementsResponseBytes>.Success(GroupSendEndorsementsResponseBytes.FromSpan(new byte[32]));
        public bool VerifyGroupSendFullToken(
            GroupSendFullTokenBytes fullToken, IReadOnlyList<PublicIdentityId> recipientAcis, DateTimeOffset utcNow, ServerSecretParamsBytes serverSecretParams) => true;
    }

    private sealed class StubTimeProvider : IDateTimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 4, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class TestDbFactory(DbContextOptions<PercolatorDbContext> options) : IDbContextFactory<PercolatorDbContext>
    {
        public PercolatorDbContext CreateDbContext() => new(options);
    }

    [Test]
    public async Task SaveAndLoad_StructuredMembersAndPendingProvenance_RoundTrips()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<PercolatorDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var keepAlive = new PercolatorDbContext(options);
        await keepAlive.Database.EnsureCreatedAsync();

        var repo = new SqliteRelayLedgerRepository(new TestDbFactory(options));
        var channelId = ChannelId.New();
        var relayId = PublicIdentityId.New();
        var adminProof = ZkPresentationBytes.FromSpan(Enumerable.Repeat((byte)1, 65).ToArray());
        var pendingCipher = UuidCiphertextBytes.FromSpan(Enumerable.Repeat((byte)2, 65).ToArray());
        var title = EncryptedFieldBytes.FromSpan(new byte[] { 10, 20 });
        var timer = EncryptedFieldBytes.FromSpan(new byte[] { 30, 40 });
        var cred = EncryptedFieldBytes.FromSpan(new byte[] { 50, 60 });

        var ledger = RelayGroupLedger.CreateGenesis(
            channelId,
            relayId,
            title,
            timer,
            cred,
            new[] { (pendingCipher, ChannelRole.Member) },
            ZkGroupPublicParams.FromSpan(new byte[64]),
            adminProof,
            ServerSecretParamsBytes.FromSpan(new byte[64]),
            new StubVerifier(),
            new StubTimeProvider()).Value!;

        await repo.SaveAsync(ledger);
        var loaded = await repo.GetByChannelIdAsync(channelId);

        loaded.Should().NotBeNull();
        loaded!.EncryptedTitle.Should().Be(title);
        loaded.EncryptedDisappearingTimer.Should().Be(timer);
        loaded.ActiveMembers.Should().HaveCount(1);
        loaded.PendingMembers.Should().ContainKey(pendingCipher);
    }
}
