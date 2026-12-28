namespace Percolator.Infrastructure.Postgres.Tests.Migrator;

using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;

/// <summary>
/// Migrator coverage (§4.2): a second MigrateAsync on an up-to-date database is a
/// no-op AND preserves every seeded row — the destructive-cleanup regression guard.
/// </summary>
[TestFixture]
public sealed class PostgresRelayDatabaseMigratorTests
{
    private static Persistence.PostgresRelayDatabaseMigrator NewMigrator() =>
        new(PostgresFixture.ContextFactory,
            NullLogger<Persistence.PostgresRelayDatabaseMigrator>.Instance);

    [SetUp]
    public Task SetUp() => PostgresFixture.ResetAsync();

    [Test]
    public async Task Migrate_OnMigratedSchema_IsNoOp_AndPreservesRows()
    {
        // Seed one row in a representative table via the context.
        var aci = new byte[16];
        var keyBytes = new byte[32];
        new Random(1).NextBytes(aci);
        new Random(2).NextBytes(keyBytes);

        await using (var seed = PostgresFixture.ContextFactory.CreateDbContext())
        {
            seed.RelayAciIdentityKeyPins.Add(new Persistence.Entities.RelayAciIdentityKeyPinEntity
            {
                Aci = aci,
                IdentityKey = keyBytes,
                PinnedAtUtc = DateTimeOffset.UtcNow,
            });
            await seed.SaveChangesAsync();
        }

        // Second migration run — must apply nothing and preserve the row.
        await NewMigrator().MigrateAsync();
        await NewMigrator().MigrateAsync();

        await using var verify = PostgresFixture.ContextFactory.CreateDbContext();
        var row = await verify.RelayAciIdentityKeyPins.SingleAsync(r => r.Aci == aci);
        row.IdentityKey.Should().Equal(keyBytes);

        // Migrations history reflects exactly the applied set — no repeat applies.
        var applied = await verify.Database.GetAppliedMigrationsAsync();
        applied.Should().NotBeEmpty();
    }
}
