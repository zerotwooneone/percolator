namespace Percolator.ApplicationIntegrationTests.Infrastructure;

using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.Infrastructure.Postgres.Persistence;

/// <summary>
/// §4.2 hot-path pooling coverage (H-2): the Postgres slice's
/// <see cref="IDbContextFactory{PercolatorRelayDbContext}"/> registered by
/// <c>AddPooledDbContextFactory</c> inside
/// <c>AddPercolatorRelayPostgresPersistence</c> sustains concurrent checkouts —
/// every live checkout is a distinct instance, queries run in parallel, and a
/// returned context is reused from the pool on the next checkout.
/// </summary>
[TestFixture]
public sealed class PooledRelayDbContextFactoryIntegrationTests
{
    [Test]
    public async Task PooledFactory_SustainsConcurrentCheckouts_AndRecyclesReturnedContexts()
    {
        var options = PostgresIntegrationFixture.RequirePostgres();
        await PostgresIntegrationFixture.ResetAsync().ConfigureAwait(false);
        await using var relay = await TestRelayServer.StartAsync(postgresOptions: options).ConfigureAwait(false);

        var factory = relay.Services.GetRequiredService<IDbContextFactory<PercolatorRelayDbContext>>();

        // Hold N simultaneous checkouts — a pooled factory must mint distinct live
        // instances for every outstanding checkout.
        const int concurrentCheckouts = 32;
        var contexts = Enumerable.Range(0, concurrentCheckouts)
            .Select(_ => factory.CreateDbContext())
            .ToList();
        try
        {
            contexts.Distinct().Should().HaveCount(concurrentCheckouts,
                "every outstanding pooled checkout must be a distinct live context");

            // Concurrent queries across all checkouts (schema is already migrated
            // by the boot's ApplyMigrationsStep).
            var counts = await Task.WhenAll(
                contexts.Select(c => c.PendingMailboxRegistrations.CountAsync()))
                .ConfigureAwait(false);
            counts.Should().OnlyContain(c => c == 0);
        }
        finally
        {
            foreach (var context in contexts)
            {
                await context.DisposeAsync().ConfigureAwait(false);
            }
        }

        // H-2's observable: a returned context is recycled from the pool instead of
        // being re-allocated (a non-pooled AddDbContextFactory always allocates).
        var recycled = factory.CreateDbContext();
        try
        {
            contexts.Should().Contain(recycled,
                "the pooled factory must hand back a previously returned context instance");
        }
        finally
        {
            await recycled.DisposeAsync().ConfigureAwait(false);
        }
    }
}
