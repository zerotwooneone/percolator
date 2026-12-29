namespace Percolator.ApplicationIntegrationTests.Hosting;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Hosting;
using Percolator.ApplicationIntegrationTests.Harness;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities.Ports;
using Percolator.Infrastructure.Events;
using Percolator.Infrastructure.Maintenance;
using Percolator.PluginSdk.Events;

/// <summary>
/// Wire-driven P-3 lifecycle: personas apply over real gRPC
/// (<c>RegisterMailbox</c>), the <c>MaxPendingRegistrations</c> cap rejects the
/// overflow applicant with <c>ResourceExhausted</c>, re-requests keep
/// <c>requested_at_utc</c>, moderation decisions latch through
/// <see cref="IExchangeRegistrationModerationService"/>, and a forward-dated
/// <see cref="RelayPendingRegistrationPruner"/> sweep frees quota — ending in a
/// real approved-and-linked E2EE exchange. Repository behavior itself is
/// covered by <c>PendingMailboxRegistrationContractTests</c>; the single direct
/// DB read retained here proves the wire re-request did not mutate the row.
/// </summary>
[TestFixture]
public sealed class PendingRegistrationLifecycleIntegrationTests
{
    [TestCase(RelayPersistenceProvider.Sqlite)]
    [TestCase(RelayPersistenceProvider.Postgres)]
    public async Task PendingRegistration_CapLatchAndTtlPrune_Lifecycle(RelayPersistenceProvider provider)
    {
        var postgresOptions = await TestRelayServerBootstrap.ResolvePostgresOptionsAsync(provider).ConfigureAwait(false);
        var policy = new RelayHostingPolicy(
            registrationStrategy: RelayRegistrationStrategy.ApprovalRequired,
            autoApproveLocalhost: false,
            maxPendingRegistrations: 2);
        await using var relay = await TestRelayServer.StartAsync(policy, postgresOptions: postgresOptions)
            .ConfigureAwait(false);

        if (provider == RelayPersistenceProvider.Postgres)
        {
            // INV-PG-OPERATIONAL-SCHEMA-ONLY: a Postgres relay has no local
            // identity key store — signing keys load from the mounted secret
            // files. The ops-snapshot port resolves over the live in-memory
            // components on either leg (ServeComposition parity).
            relay.Services.GetService<ILocalIdentityKeyStore>().Should().BeNull(
                "the Postgres composition must not register a local identity key store");
            relay.Services.GetRequiredService<IRelayOpsSnapshot>().Capture().Should().NotBeNull();
        }

        await using var topology = new TestNetworkTopology();
        var applicantA = await topology.Persona("ApplicantA").BuildAsync().ConfigureAwait(false);
        var applicantB = await topology.Persona("ApplicantB").BuildAsync().ConfigureAwait(false);
        var applicantC = await topology.Persona("ApplicantC").BuildAsync().ConfigureAwait(false);
        var applicantD = await topology.Persona("ApplicantD").BuildAsync().ConfigureAwait(false);

        // DrainScheduler races: linking publishes MailboxBindingChangedEvent which
        // wakes each persona's drain loop to retry provisioning on backoff — that
        // retry would silently re-insert a pruned pending row. Quiesce drain on
        // every applicant until the lifecycle decisions land.
        await applicantA.StopDrainAsync().ConfigureAwait(false);
        await applicantB.StopDrainAsync().ConfigureAwait(false);
        await applicantC.StopDrainAsync().ConfigureAwait(false);
        await applicantD.StopDrainAsync().ConfigureAwait(false);

        await using var scope = relay.Services.CreateAsyncScope();
        var moderation = scope.ServiceProvider.GetRequiredService<IExchangeRegistrationModerationService>();
        var pendingRepo = scope.ServiceProvider.GetRequiredService<IPendingMailboxRegistrationRepository>();
        var eventBus = relay.Services.GetRequiredService<InMemoryEventBus>();

        // 1. A and B apply → PendingApproval (cap 2/2).
        var applyA = await applicantA.ApplyForMailboxAsync(relay.Endpoint, relay.RelaySigningPublicKey).ConfigureAwait(false);
        applyA.IsFailure.Should().BeTrue();
        applyA.Error!.Code.Should().Be("RELAY_REGISTRATION_PENDING_APPROVAL");
        var applyB = await applicantB.ApplyForMailboxAsync(relay.Endpoint, relay.RelaySigningPublicKey).ConfigureAwait(false);
        applyB.Error!.Code.Should().Be("RELAY_REGISTRATION_PENDING_APPROVAL");

        var pending = await moderation.GetPendingRegistrationsAsync(relay.RelayIdentityId).ConfigureAwait(false);
        pending.Select(r => r.ApplicantIdentityId).Should()
            .Contain(applicantA.IdentityId).And.Contain(applicantB.IdentityId);
        var aRequestedAt = (await pendingRepo.GetByApplicantIdentityIdAsync(applicantA.IdentityId).ConfigureAwait(false))!
            .RequestedAtUtc;

        // 2. Third applicant overflows the cap → ResourceExhausted over gRPC.
        var applyC = await applicantC.ApplyForMailboxAsync(relay.Endpoint, relay.RelaySigningPublicKey).ConfigureAwait(false);
        applyC.IsFailure.Should().BeTrue();
        applyC.Error!.Code.Should().Be("RELAY_REGISTER_FAILED");
        applyC.Error.Description.Should().Contain("ResourceExhausted");

        // 3. Pending re-request keeps the original row (upsert conflict path —
        //    no quota consumption, no timestamp refresh).
        var reapplyA = await applicantA.ApplyForMailboxAsync(relay.Endpoint, relay.RelaySigningPublicKey).ConfigureAwait(false);
        reapplyA.Error!.Code.Should().Be("RELAY_REGISTRATION_PENDING_APPROVAL");
        (await pendingRepo.GetByApplicantIdentityIdAsync(applicantA.IdentityId).ConfigureAwait(false))!
            .RequestedAtUtc.Should().Be(aRequestedAt,
                "a wire re-request must hit the upsert conflict path without refreshing requested_at_utc");

        // 4. Moderation: approve A, reject B — latched decisions.
        (await moderation.ApproveAsync(relay.RelayIdentityId, applicantA.IdentityId).ConfigureAwait(false))
            .IsSuccess.Should().BeTrue();
        (await moderation.RejectAsync(relay.RelayIdentityId, applicantB.IdentityId).ConfigureAwait(false))
            .IsSuccess.Should().BeTrue();

        // 5. Rejected applicant re-applying is refused hard (Unavailable).
        var reapplyB = await applicantB.ApplyForMailboxAsync(relay.Endpoint, relay.RelaySigningPublicKey).ConfigureAwait(false);
        reapplyB.IsFailure.Should().BeTrue();
        reapplyB.Error!.Code.Should().Be("RELAY_REGISTER_FAILED");

        // 6. C now fits the freed slot (pending count = 1 after A's approval).
        var applyC2 = await applicantC.ApplyForMailboxAsync(relay.Endpoint, relay.RelaySigningPublicKey).ConfigureAwait(false);
        applyC2.Error!.Code.Should().Be("RELAY_REGISTRATION_PENDING_APPROVAL");

        // 7. TTL prune with a forward-dated clock: C's pending row (written at
        //    real now) is stale 8 days later; Approved/Rejected rows are latched
        //    decisions and must survive.
        int purgedCount = 0;
        using var subscription = eventBus.Subscribe<RelayPendingRegistrationsPrunedEvent>((e, _) =>
        {
            purgedCount = e.PurgedCount;
            return ValueTask.CompletedTask;
        });
        var pruner = new RelayPendingRegistrationPruner(
            pendingRepo,
            relay.Services.GetRequiredService<IEventPublisher>(),
            new MutableTimeProvider(DateTimeOffset.UtcNow.AddDays(8)),
            NullLogger<RelayPendingRegistrationPruner>.Instance,
            relay.RelayIdentityId,
            pendingTtl: TimeSpan.FromDays(7));

        int swept = await pruner.SweepAsync().ConfigureAwait(false);

        swept.Should().Be(1, "only C's stale PendingApproval row is swept — decided rows never prune");
        purgedCount.Should().Be(1);
        (await pendingRepo.GetByApplicantIdentityIdAsync(applicantC.IdentityId).ConfigureAwait(false))
            .Should().BeNull();
        (await pendingRepo.GetByApplicantIdentityIdAsync(applicantA.IdentityId).ConfigureAwait(false))!
            .Status.Should().Be(RegistrationModerationStatus.Approved);
        (await pendingRepo.GetByApplicantIdentityIdAsync(applicantB.IdentityId).ConfigureAwait(false))!
            .Status.Should().Be(RegistrationModerationStatus.Rejected);

        // 8. Freed quota: D applies → lands PendingApproval again.
        var applyD = await applicantD.ApplyForMailboxAsync(relay.Endpoint, relay.RelaySigningPublicKey).ConfigureAwait(false);
        applyD.Error!.Code.Should().Be("RELAY_REGISTRATION_PENDING_APPROVAL");

        // 9. Approved persona completes the real link (provisioned + prekeys) and
        //    exchanges E2EE chat with a newly approved applicant.
        await applicantA.ResumeDrainAsync().ConfigureAwait(false);
        await applicantA.LinkRelayAsync(relay.Endpoint, relay.RelaySigningPublicKey).ConfigureAwait(false);

        (await moderation.ApproveAsync(relay.RelayIdentityId, applicantD.IdentityId).ConfigureAwait(false))
            .IsSuccess.Should().BeTrue();
        await applicantD.ResumeDrainAsync().ConfigureAwait(false);
        await applicantD.LinkRelayAsync(relay.Endpoint, relay.RelaySigningPublicKey).ConfigureAwait(false);

        await topology.PairPersonasAsync(applicantA, applicantD, relay.Endpoint, relay.RelayIdentityId)
            .ConfigureAwait(false);
        var channelA = ChannelIdFor(applicantA, applicantD, relay);
        var channelD = ChannelIdFor(applicantD, applicantA, relay);
        await applicantA.SendChatAsync(channelA, "post-approval hello", applicantD.IdentityId).ConfigureAwait(false);
        await applicantD.WaitForMessageAsync(channelD, "post-approval hello", TimeSpan.FromSeconds(15)).ConfigureAwait(false);
    }

    private static Percolator.Domain.Channels.ValueObjects.ChannelId ChannelIdFor(
        TestPersonaNode self, TestPersonaNode peer, TestRelayServer relay) =>
        Percolator.Domain.Channels.ValueObjects.ChannelId.DeterministicForDirect(
            self.IdentityId, peer.IdentityId, relay.RelayIdentityId);
}
