namespace Percolator.Infrastructure.Postgres.Tests.Contracts;

using System;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;

/// <summary>
/// Tier-2 contract parity for pending mailbox registrations — save/get, moderation
/// status transitions, per-relay pending listing.
/// </summary>
public abstract class PendingMailboxRegistrationRepositoryContractTests
{
    protected abstract Task<IPendingMailboxRegistrationRepository> CreateRepositoryAsync();
    protected abstract Task ResetAsync();

    [SetUp]
    public Task SetUp() => ResetAsync();

    [Test]
    public async Task Save_ThenGetByApplicant_RoundTrips()
    {
        var repo = await CreateRepositoryAsync();
        var relayId = PublicIdentityId.New();
        var applicant = PublicIdentityId.New();
        var requested = DateTimeOffset.UtcNow;

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, applicant, RegistrationModerationStatus.PendingApproval, requested));

        var loaded = await repo.GetByApplicantIdentityIdAsync(applicant);
        loaded.Should().NotBeNull();
        loaded!.Status.Should().Be(RegistrationModerationStatus.PendingApproval);
        loaded.RelayIdentityId.Should().Be(relayId);
    }

    [Test]
    public async Task UpdateStatus_TransitionsToTerminal()
    {
        var repo = await CreateRepositoryAsync();
        var relayId = PublicIdentityId.New();
        var applicant = PublicIdentityId.New();

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, applicant, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));

        await repo.UpdateStatusAsync(relayId, applicant, RegistrationModerationStatus.Approved);

        var loaded = await repo.GetByApplicantIdentityIdAsync(applicant);
        loaded!.Status.Should().Be(RegistrationModerationStatus.Approved);
    }

    [Test]
    public async Task SaveAsync_OnDecidedRow_LeavesDecisionIntact()
    {
        var repo = await CreateRepositoryAsync();
        var relayId = PublicIdentityId.New();
        var applicant = PublicIdentityId.New();
        var requested = DateTimeOffset.UtcNow;

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, applicant, RegistrationModerationStatus.PendingApproval, requested));
        await repo.UpdateStatusAsync(relayId, applicant, RegistrationModerationStatus.Approved);

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, applicant, RegistrationModerationStatus.PendingApproval, requested));

        var loaded = await repo.GetByApplicantIdentityIdAsync(applicant);
        loaded!.Status.Should().Be(RegistrationModerationStatus.Approved);
    }

    [Test]
    public async Task UpdateStatus_OnDecidedRow_IsNoOp()
    {
        var repo = await CreateRepositoryAsync();
        var relayId = PublicIdentityId.New();
        var applicant = PublicIdentityId.New();

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, applicant, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));
        await repo.UpdateStatusAsync(relayId, applicant, RegistrationModerationStatus.Approved);

        await repo.UpdateStatusAsync(relayId, applicant, RegistrationModerationStatus.Rejected);

        var loaded = await repo.GetByApplicantIdentityIdAsync(applicant);
        loaded!.Status.Should().Be(RegistrationModerationStatus.Approved);
    }

    [Test]
    public async Task GetPendingByRelayId_ReturnsOnlyPendingForThatRelay()
    {
        var repo = await CreateRepositoryAsync();
        var relayId = PublicIdentityId.New();
        var otherRelay = PublicIdentityId.New();

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, PublicIdentityId.New(), RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));
        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, PublicIdentityId.New(), RegistrationModerationStatus.Approved, DateTimeOffset.UtcNow));
        await repo.SaveAsync(new PendingMailboxRegistration(
            otherRelay, PublicIdentityId.New(), RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));

        var pending = await repo.GetPendingByRelayIdAsync(relayId);
        pending.Should().HaveCount(1);
    }
}

[TestFixture]
public sealed class SqlitePendingMailboxRegistrationRepositoryContractTests : PendingMailboxRegistrationRepositoryContractTests
{
    private SqliteRelayTestDbFactory _factory = null!;

    [TearDown]
    public void FixtureTearDown()
    {
        _factory?.Dispose();
        _factory = null!;
    }

    protected override Task<IPendingMailboxRegistrationRepository> CreateRepositoryAsync() =>
        Task.FromResult<IPendingMailboxRegistrationRepository>(
            new Percolator.Infrastructure.Persistence.Repositories.SqlitePendingMailboxRegistrationRepository(_factory));

    protected override Task ResetAsync()
    {
        _factory?.Dispose();
        _factory = new SqliteRelayTestDbFactory();
        return Task.CompletedTask;
    }
}

[TestFixture]
public sealed class PostgresPendingMailboxRegistrationRepositoryContractTests : PendingMailboxRegistrationRepositoryContractTests
{
    protected override Task<IPendingMailboxRegistrationRepository> CreateRepositoryAsync() =>
        Task.FromResult<IPendingMailboxRegistrationRepository>(
            new Infrastructure.Postgres.Persistence.Repositories.PostgresPendingMailboxRegistrationRepository(PostgresFixture.ContextFactory));

    protected override Task ResetAsync() => PostgresFixture.ResetAsync();
}
