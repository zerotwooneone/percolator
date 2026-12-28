namespace Percolator.Infrastructure.Postgres.Tests.Contracts;

using System.Threading.Tasks;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;

/// <summary>
/// Tier-2 contract parity for local relay↔applicant authorizations — idempotent
/// authorize + membership probe.
/// </summary>
public abstract class LocalRelayAssociationRepositoryContractTests
{
    protected abstract Task<ILocalRelayAssociationRepository> CreateRepositoryAsync();
    protected abstract Task ResetAsync();

    [SetUp]
    public Task SetUp() => ResetAsync();

    [Test]
    public async Task IsAuthorized_UnknownApplicant_False()
    {
        var repo = await CreateRepositoryAsync();
        (await repo.IsAuthorizedAsync(PublicIdentityId.New())).Should().BeFalse();
    }

    [Test]
    public async Task Authorize_ThenIsAuthorized_True_AndIdempotent()
    {
        var repo = await CreateRepositoryAsync();
        var relayId = PublicIdentityId.New();
        var applicant = PublicIdentityId.New();

        await repo.AuthorizeAsync(relayId, applicant);
        await repo.AuthorizeAsync(relayId, applicant); // repeat must not throw

        (await repo.IsAuthorizedAsync(applicant)).Should().BeTrue();
        (await repo.IsAuthorizedAsync(PublicIdentityId.New())).Should().BeFalse();
    }
}

[TestFixture]
public sealed class SqliteLocalRelayAssociationRepositoryContractTests : LocalRelayAssociationRepositoryContractTests
{
    private SqliteRelayTestDbFactory _factory = null!;

    [TearDown]
    public void FixtureTearDown()
    {
        _factory?.Dispose();
        _factory = null!;
    }

    protected override Task<ILocalRelayAssociationRepository> CreateRepositoryAsync() =>
        Task.FromResult<ILocalRelayAssociationRepository>(
            new Percolator.Infrastructure.Persistence.Repositories.SqliteLocalRelayAssociationRepository(_factory));

    protected override Task ResetAsync()
    {
        _factory?.Dispose();
        _factory = new SqliteRelayTestDbFactory();
        return Task.CompletedTask;
    }
}

[TestFixture]
public sealed class PostgresLocalRelayAssociationRepositoryContractTests : LocalRelayAssociationRepositoryContractTests
{
    protected override Task<ILocalRelayAssociationRepository> CreateRepositoryAsync() =>
        Task.FromResult<ILocalRelayAssociationRepository>(
            new Infrastructure.Postgres.Persistence.Repositories.PostgresLocalRelayAssociationRepository(PostgresFixture.ContextFactory));

    protected override Task ResetAsync() => PostgresFixture.ResetAsync();
}
