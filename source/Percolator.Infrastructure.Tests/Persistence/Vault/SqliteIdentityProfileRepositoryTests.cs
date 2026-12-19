using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Repositories;

namespace Percolator.Infrastructure.Tests.Persistence.Vault;

[TestFixture]
public class SqliteIdentityProfileRepositoryTests
{
    private SqliteConnection _connection = null!;
    private IDbContextFactory<PercolatorDbContext> _dbFactory = null!;
    private SqliteIdentityProfileRepository _sut = null!;

    [SetUp]
    public async Task SetUp()
    {
        SQLitePCL.Batteries_V2.Init();
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddDbContextFactory<PercolatorDbContext>(opt => opt.UseSqlite(_connection));
        var sp = services.BuildServiceProvider();
        _dbFactory = sp.GetRequiredService<IDbContextFactory<PercolatorDbContext>>();

        await using var db = await _dbFactory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();

        _sut = new SqliteIdentityProfileRepository(_dbFactory);
    }

    [TearDown]
    public async Task TearDown() => await _connection.DisposeAsync();

    [Test]
    public async Task SaveAsync_And_GetByIdAsync_RoundTripsProfileRevision()
    {
        var id = PublicIdentityId.New();
        var profile = IdentityProfile.Create(id, "Alice", IdentityRole.UserPersona, new FixedTimeProvider()).Value!;
        await _sut.SaveAsync(profile);

        profile.IncrementProfileRevision();
        profile.IncrementProfileRevision();
        await _sut.SaveAsync(profile);

        var loaded = await _sut.GetByIdAsync(id);
        loaded.Should().NotBeNull();
        loaded!.ProfileRevision.Should().Be(3);
    }

    private sealed class FixedTimeProvider : IDateTimeProvider
    {
        public DateTimeOffset UtcNow => new(2026, 10, 10, 12, 0, 0, TimeSpan.Zero);
    }
}
