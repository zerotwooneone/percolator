namespace Percolator.Infrastructure.Postgres.Tests.Contracts;

using System;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;

/// <summary>
/// Tier-2 contract parity for pending mailbox registrations — save/get, moderation
/// status transitions, per-relay pending listing.
/// </summary>
public abstract class PendingMailboxRegistrationRepositoryContractTests
{
    private static readonly IdentityKey TestKey =
        IdentityKey.FromBytes(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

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
            relayId, applicant, TestKey, RegistrationModerationStatus.PendingApproval, requested));

        var loaded = await repo.GetByApplicantIdentityIdAsync(applicant);
        loaded.Should().NotBeNull();
        loaded!.Status.Should().Be(RegistrationModerationStatus.PendingApproval);
        loaded.RelayIdentityId.Should().Be(relayId);
        loaded.ApplicantIdentityKey.ToArray().Should().Equal(TestKey.ToArray());
    }

    [Test]
    public async Task UpdateStatus_TransitionsToTerminal()
    {
        var repo = await CreateRepositoryAsync();
        var relayId = PublicIdentityId.New();
        var applicant = PublicIdentityId.New();

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, applicant, TestKey, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));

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
            relayId, applicant, TestKey, RegistrationModerationStatus.PendingApproval, requested));
        await repo.UpdateStatusAsync(relayId, applicant, RegistrationModerationStatus.Approved);

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, applicant, TestKey, RegistrationModerationStatus.PendingApproval, requested));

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
            relayId, applicant, TestKey, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));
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
            relayId, PublicIdentityId.New(), TestKey, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));
        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, PublicIdentityId.New(), TestKey, RegistrationModerationStatus.Approved, DateTimeOffset.UtcNow));
        await repo.SaveAsync(new PendingMailboxRegistration(
            otherRelay, PublicIdentityId.New(), TestKey, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));

        var pending = await repo.GetPendingByRelayIdAsync(relayId);
        pending.Should().HaveCount(1);
    }

    [Test]
    public async Task CountPendingByRelayId_CountsOnlyPendingForThatRelay()
    {
        var repo = await CreateRepositoryAsync();
        var relayId = PublicIdentityId.New();
        var otherRelay = PublicIdentityId.New();

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, PublicIdentityId.New(), TestKey, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));
        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, PublicIdentityId.New(), TestKey, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));
        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, PublicIdentityId.New(), TestKey, RegistrationModerationStatus.Blocked, DateTimeOffset.UtcNow));
        await repo.SaveAsync(new PendingMailboxRegistration(
            otherRelay, PublicIdentityId.New(), TestKey, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));

        var count = await repo.CountPendingByRelayIdAsync(relayId);
        count.Should().Be(2);
    }

    [Test]
    public async Task PruneStalePending_DeletesOnlyStalePendingForThatRelay()
    {
        var repo = await CreateRepositoryAsync();
        var relayId = PublicIdentityId.New();
        var otherRelay = PublicIdentityId.New();
        var stale = DateTimeOffset.UtcNow.AddDays(-30);
        var fresh = DateTimeOffset.UtcNow;
        var cutoff = DateTimeOffset.UtcNow.AddDays(-7);

        var stalePending = PublicIdentityId.New();
        var freshPending = PublicIdentityId.New();
        var staleRejected = PublicIdentityId.New();
        var staleBlocked = PublicIdentityId.New();
        var staleApproved = PublicIdentityId.New();
        var otherRelayStale = PublicIdentityId.New();

        await repo.SaveAsync(new PendingMailboxRegistration(relayId, stalePending, TestKey, RegistrationModerationStatus.PendingApproval, stale));
        await repo.SaveAsync(new PendingMailboxRegistration(relayId, freshPending, TestKey, RegistrationModerationStatus.PendingApproval, fresh));
        await repo.SaveAsync(new PendingMailboxRegistration(relayId, staleRejected, TestKey, RegistrationModerationStatus.Rejected, stale));
        await repo.SaveAsync(new PendingMailboxRegistration(relayId, staleBlocked, TestKey, RegistrationModerationStatus.Blocked, stale));
        await repo.SaveAsync(new PendingMailboxRegistration(relayId, staleApproved, TestKey, RegistrationModerationStatus.Approved, stale));
        await repo.SaveAsync(new PendingMailboxRegistration(otherRelay, otherRelayStale, TestKey, RegistrationModerationStatus.PendingApproval, stale));

        var purged = await repo.PruneStalePendingRegistrationsAsync(relayId, cutoff);

        purged.Should().Be(1);
        (await repo.GetByApplicantIdentityIdAsync(stalePending)).Should().BeNull();
        (await repo.GetByApplicantIdentityIdAsync(freshPending)).Should().NotBeNull("fresh pending rows are retained");
        (await repo.GetByApplicantIdentityIdAsync(staleRejected)).Should().NotBeNull("Rejected is a latched anti-abuse decision");
        (await repo.GetByApplicantIdentityIdAsync(staleBlocked)).Should().NotBeNull("Blocked is a latched anti-abuse decision");
        (await repo.GetByApplicantIdentityIdAsync(staleApproved)).Should().NotBeNull("Approved decisions are retained");
        (await repo.GetByApplicantIdentityIdAsync(otherRelayStale)).Should().NotBeNull("prune is scoped to the owning relay");
    }

    [Test]
    public async Task PruneStalePending_WhenNothingStale_ReturnsZero()
    {
        var repo = await CreateRepositoryAsync();
        var relayId = PublicIdentityId.New();

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, PublicIdentityId.New(), TestKey, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));

        var purged = await repo.PruneStalePendingRegistrationsAsync(relayId, DateTimeOffset.UtcNow.AddDays(-7));
        purged.Should().Be(0);
    }

    [Test]
    public async Task DeleteByApplicant_RemovesAllRowsForThatApplicantOnly()
    {
        var repo = await CreateRepositoryAsync();
        var relayId = PublicIdentityId.New();
        var otherRelay = PublicIdentityId.New();
        var applicant = PublicIdentityId.New();
        var otherApplicant = PublicIdentityId.New();

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, applicant, TestKey, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));
        await repo.SaveAsync(new PendingMailboxRegistration(
            otherRelay, applicant, TestKey, RegistrationModerationStatus.Approved, DateTimeOffset.UtcNow));
        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, otherApplicant, TestKey, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));

        await repo.DeleteByApplicantAsync(applicant);

        (await repo.GetByApplicantIdentityIdAsync(applicant)).Should().BeNull(
            "account deletion must clear the applicant's moderation rows on every relay");
        (await repo.GetByApplicantIdentityIdAsync(otherApplicant)).Should().NotBeNull(
            "unrelated applicants are untouched");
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
