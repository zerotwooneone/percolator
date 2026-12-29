namespace Percolator.Relay.Domain;

/// <summary>
/// Whether the serve composition includes ApplyMigrationsStep in its ordered
/// step list. Replaces any boolean RunMigrations flag (§2.1, §2.2).
/// </summary>
internal enum StartupMigrationPolicy
{
    ApplyMigrations,
    SkipMigrations,
}
