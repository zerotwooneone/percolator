namespace Percolator.ApplicationIntegrationTests.Hosting;

using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Application.Hosting;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;

/// <summary>
/// §4.2 moderation round-trip over the real persistence providers: a staged
/// <see cref="RegistrationModerationStatus.PendingApproval"/> registration is
/// listed, decided, and latched through
/// <see cref="IExchangeRegistrationModerationService"/> — on the Sqlite harness
/// provider and on the Testcontainers Postgres slice. The relay boots through
/// the shared <see cref="RelayStartupWorkflow"/> on both, so each case also
/// covers the real boot path on its provider.
/// </summary>
[TestFixture]
public sealed class ExchangeRegistrationModerationServiceIntegrationTests
{
    public enum RelayPersistenceProvider
    {
        Sqlite,
        Postgres,
    }

    [TestCase(RelayPersistenceProvider.Sqlite, RegistrationModerationStatus.Approved)]
    [TestCase(RelayPersistenceProvider.Sqlite, RegistrationModerationStatus.Rejected)]
    [TestCase(RelayPersistenceProvider.Sqlite, RegistrationModerationStatus.Blocked)]
    [TestCase(RelayPersistenceProvider.Postgres, RegistrationModerationStatus.Approved)]
    [TestCase(RelayPersistenceProvider.Postgres, RegistrationModerationStatus.Rejected)]
    [TestCase(RelayPersistenceProvider.Postgres, RegistrationModerationStatus.Blocked)]
    public async Task PendingRegistration_ListsDecidesAndLatches(
        RelayPersistenceProvider provider,
        RegistrationModerationStatus decision)
    {
        await using var relay = await StartRelayAsync(provider).ConfigureAwait(false);
        var applicantId = PublicIdentityId.New();
        var staged = new PendingMailboxRegistration(
            relay.RelayIdentityId,
            applicantId,
            RegistrationModerationStatus.PendingApproval,
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

        await using var scope = relay.Services.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IPendingMailboxRegistrationRepository>();
        var moderation = scope.ServiceProvider.GetRequiredService<IExchangeRegistrationModerationService>();

        // Stage + list.
        await repo.SaveAsync(staged).ConfigureAwait(false);
        var pending = await moderation.GetPendingRegistrationsAsync(relay.RelayIdentityId).ConfigureAwait(false);
        pending.Should().Contain(r =>
            r.ApplicantIdentityId == applicantId &&
            r.Status == RegistrationModerationStatus.PendingApproval);

        // Decide through the real service.
        var decisionResult = await DecideAsync(moderation, relay.RelayIdentityId, applicantId, decision)
            .ConfigureAwait(false);
        decisionResult.IsSuccess.Should().BeTrue();

        var decided = await repo.GetByApplicantIdentityIdAsync(applicantId).ConfigureAwait(false);
        decided.Should().NotBeNull();
        decided!.Status.Should().Be(decision);
        decided.DecidedAtUtc.Should().NotBeNull();

        // A decided row leaves the pending list.
        var pendingAfter = await moderation.GetPendingRegistrationsAsync(relay.RelayIdentityId).ConfigureAwait(false);
        pendingAfter.Should().NotContain(r => r.ApplicantIdentityId == applicantId);

        // Latch (D-2): a different second decision cannot re-open or overwrite —
        // the repository's PendingApproval-guarded update is a guarded no-op.
        var counter = decision == RegistrationModerationStatus.Approved
            ? RegistrationModerationStatus.Rejected
            : RegistrationModerationStatus.Approved;
        var relatchResult = await DecideAsync(moderation, relay.RelayIdentityId, applicantId, counter)
            .ConfigureAwait(false);
        relatchResult.IsSuccess.Should().BeTrue();

        var afterRelatch = await repo.GetByApplicantIdentityIdAsync(applicantId).ConfigureAwait(false);
        afterRelatch.Should().NotBeNull();
        afterRelatch!.Status.Should().Be(decision);
    }

    private static Task<DomainResult> DecideAsync(
        IExchangeRegistrationModerationService moderation,
        PublicIdentityId relayIdentityId,
        PublicIdentityId applicantId,
        RegistrationModerationStatus decision) =>
        decision switch
        {
            RegistrationModerationStatus.Approved => moderation.ApproveAsync(relayIdentityId, applicantId),
            RegistrationModerationStatus.Rejected => moderation.RejectAsync(relayIdentityId, applicantId),
            RegistrationModerationStatus.Blocked => moderation.BlockAsync(relayIdentityId, applicantId),
            _ => throw new ArgumentOutOfRangeException(nameof(decision), decision, "Only terminal decisions are dispatchable."),
        };

    private static async Task<TestRelayServer> StartRelayAsync(RelayPersistenceProvider provider) =>
        provider switch
        {
            RelayPersistenceProvider.Sqlite => await TestRelayServer.StartAsync().ConfigureAwait(false),
            RelayPersistenceProvider.Postgres => await StartPostgresRelayAsync().ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null),
        };

    private static async Task<TestRelayServer> StartPostgresRelayAsync()
    {
        var options = PostgresIntegrationFixture.RequirePostgres();
        await PostgresIntegrationFixture.ResetAsync().ConfigureAwait(false);
        return await TestRelayServer.StartAsync(postgresOptions: options).ConfigureAwait(false);
    }
}
