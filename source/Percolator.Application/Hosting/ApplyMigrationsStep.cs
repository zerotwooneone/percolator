namespace Percolator.Application.Hosting;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;

/// <summary>
/// Applies the relay persistence schema via <see cref="IRelayDatabaseMigrator"/>
/// before the generic host starts, so hosted pruners never touch an unmigrated
/// schema. Compositions running <c>SkipMigrations</c> simply omit this step
/// from their ordered list — it is never a parameter here.
/// </summary>
public sealed class ApplyMigrationsStep : IRelayLifecycleStep
{
    private readonly IRelayDatabaseMigrator _migrator;

    public ApplyMigrationsStep(IRelayDatabaseMigrator migrator)
    {
        ArgumentNullException.ThrowIfNull(migrator);
        _migrator = migrator;
    }

    public string Name => "ApplyMigrations";

    public async Task<DomainResult> ExecuteAsync(
        RelayLifecycleContext context,
        CancellationToken ct = default)
    {
        await _migrator.MigrateAsync(ct).ConfigureAwait(false);
        return DomainResult.Success();
    }
}
