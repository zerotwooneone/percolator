namespace Percolator.Infrastructure.Postgres.DependencyInjection;

using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities.Ports;
using Percolator.Infrastructure.Postgres.Persistence;
using Percolator.Infrastructure.Postgres.Persistence.Repositories;
using Percolator.Infrastructure.Security;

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

        services.AddDbContextFactory<PercolatorRelayDbContext>((_, dbOptions) =>
            dbOptions.UseNpgsql(options.BuildConnectionString()));

        services.AddSingleton<IRelayDatabaseMigrator, PostgresRelayDatabaseMigrator>();

        // Relay persistence adapters — stateless over the pooled context factory, so
        // singletons (REPO-001: no captive scoped DbContext anywhere on this path).
        services.AddSingleton<ILocalIdentityKeyStore, PostgresLocalIdentityKeyStore>();
        services.AddSingleton<IRelaySigningKeyProvider, LocalIdentityStoreRelaySigningKeyProvider>();
        services.AddSingleton<IRelayAciIdentityKeyPinRepository, PostgresRelayAciIdentityKeyPinRepository>();
        services.AddSingleton<PostgresRelayServerSecretParamsProvider>();
        services.AddSingleton<IRelayServerSecretParamsProvider>(sp => sp.GetRequiredService<PostgresRelayServerSecretParamsProvider>());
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

        return services;
    }
}
