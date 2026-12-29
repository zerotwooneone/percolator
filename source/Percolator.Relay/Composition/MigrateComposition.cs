namespace Percolator.Relay.Composition;

using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Postgres.DependencyInjection;

/// <summary>
/// The <c>migrate</c>-verb composition root: the Postgres persistence slice
/// minus every <see cref="IHostedService"/> — exactly the split-role
/// DDL-capable one-shot a deploy step or init container runs while the
/// runtime role stays DML-only. It registers no secrets, sockets, or
/// moderation surface; the caller resolves the migrator and exits.
/// </summary>
internal static class MigrateComposition
{
    public static ServiceProvider BuildProvider(PostgresRelayStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var services = new ServiceCollection();

        services.AddLogging(logging => logging.AddPrivacyClampedLogging());
        services.AddPercolatorRelayPostgresPersistence(options);

        // Hosted pruners are excluded at registration, not merely never
        // started — a migration one-shot runs no background lifecycle.
        services.RemoveAll<IHostedService>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
        });
    }
}
