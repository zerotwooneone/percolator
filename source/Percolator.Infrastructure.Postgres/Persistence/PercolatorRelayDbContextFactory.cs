namespace Percolator.Infrastructure.Postgres.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

/// <summary>
/// Design-time factory so <c>dotnet ef migrations</c> can scaffold from this project
/// alone — no host startup needed. The placeholder connection string is only used to
/// resolve the provider/model; it never connects.
/// </summary>
public sealed class PercolatorRelayDbContextFactory : IDesignTimeDbContextFactory<PercolatorRelayDbContext>
{
    public PercolatorRelayDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PercolatorRelayDbContext>()
            .UseNpgsql("Host=localhost;Database=percolator_relay_design;Username=postgres;Password=design-time")
            .Options;
        return new PercolatorRelayDbContext(options);
    }
}
