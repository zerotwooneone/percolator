namespace Percolator.Infrastructure.Postgres.DependencyInjection;

using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Domain.Delivery.Ports;
using Percolator.Infrastructure.Postgres.Persistence;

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

        return services;
    }
}
