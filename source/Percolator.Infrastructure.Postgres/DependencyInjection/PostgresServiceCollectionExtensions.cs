namespace Percolator.Infrastructure.Postgres.DependencyInjection;

using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Domain.Delivery.Ports;
using Percolator.Infrastructure.Postgres.Persistence;
using Percolator.Infrastructure.Postgres.Persistence.Repositories;

public static class PostgresServiceCollectionExtensions
{
    /// <summary>
    /// PostgreSQL relay persistence slice: pooled <see cref="PercolatorRelayDbContext"/>
    /// factory, the dedicated <see cref="IRelayDatabaseMigrator"/>, and the relay-host
    /// <c>Postgres*</c> port adapters. Options are validated eagerly so a malformed
    /// composition fails at startup, not on first query.
    /// </summary>
    public static IServiceCollection AddPercolatorRelayPostgresPersistence(
        this IServiceCollection services,
        PostgresRelayStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        services.AddSingleton(options);

        services.AddPooledDbContextFactory<PercolatorRelayDbContext>((_, dbOptions) =>
            dbOptions.UseNpgsql(options.BuildConnectionString()));

        services.AddSingleton<IRelayDatabaseMigrator, PostgresRelayDatabaseMigrator>();

        // Relay persistence adapters — stateless over the pooled context factory, so
        // singletons (REPO-001: no captive scoped DbContext anywhere on this path).
        // Root secrets (IRelaySigningKeyProvider, IRelayServerSecretParamsProvider,
        // ILocalIdentityKeyStore) are intentionally NOT registered here — a Postgres
        // relay stores zero private key material (§3.2). The composition root supplies
        // them: AddConfigFileRelaySecrets in production, doubles in tests. Missing
        // registrations fail at endpoint resolve — fail-fast by design.
        services.AddSingleton<IRelayAciIdentityKeyPinRepository, PostgresRelayAciIdentityKeyPinRepository>();
        services.AddSingleton<ILocalRelayAssociationRepository, PostgresLocalRelayAssociationRepository>();
        services.AddSingleton<IPendingMailboxRegistrationRepository, PostgresPendingMailboxRegistrationRepository>();
        services.AddSingleton<IRelayPreKeyRepository, PostgresRelayPreKeyRepository>();
        services.AddSingleton<IRelayProfileRepository, PostgresRelayProfileRepository>();
        services.AddSingleton<IRelayLedgerRepository, PostgresRelayLedgerRepository>();
        services.AddSingleton<IRelayMailboxCapabilityStore, PostgresRelayMailboxCapabilityStore>();

        // Relay-side pruners — hosted in the vault slice on Sqlite compositions; a
        // Postgres relay has no vault slice, so they register here for parity.
        services.AddHostedService<Maintenance.RelayPreKeyDirectoryPruner>();
        services.AddHostedService<Maintenance.RelayProfileSlotPruner>();
        services.AddHostedService<Maintenance.RelayQueuedEnvelopePruner>();

        return services;
    }
}
