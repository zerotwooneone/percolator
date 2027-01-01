using Percolator.Application.Delivery.Events;

namespace Percolator.Infrastructure.Tests.Maintenance;

using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Maintenance;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public sealed class RelayPendingRegistrationPrunerTests
{
    private static readonly IdentityKey TestKey =
        IdentityKey.FromBytes(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

    [Test]
    public async Task SweepAsync_PurgesOnlyStalePendingRows()
    {
        using var testDb = new SqliteTestDb();
        var relayId = PublicIdentityId.New();
        var repo = new SqlitePendingMailboxRegistrationRepository(new TestDbContextFactory(testDb));
        var t0 = new DateTimeOffset(2026, 1, 8, 12, 0, 0, TimeSpan.Zero);
        var publisher = new FakeEventPublisher();
        var pruner = new RelayPendingRegistrationPruner(
            repo,
            publisher,
            new TestTimeProvider(t0),
            NullLogger<RelayPendingRegistrationPruner>.Instance,
            relayId,
            pendingTtl: TimeSpan.FromDays(7));

        var stalePending = PublicIdentityId.New();
        var freshPending = PublicIdentityId.New();
        var staleRejected = PublicIdentityId.New();
        var staleBlocked = PublicIdentityId.New();
        var otherRelayStale = PublicIdentityId.New();
        var stale = t0.AddDays(-30);

        await repo.SaveAsync(new PendingMailboxRegistration(relayId, stalePending, TestKey, RegistrationModerationStatus.PendingApproval, stale));
        await repo.SaveAsync(new PendingMailboxRegistration(relayId, freshPending, TestKey, RegistrationModerationStatus.PendingApproval, t0));
        await repo.SaveAsync(new PendingMailboxRegistration(relayId, staleRejected, TestKey, RegistrationModerationStatus.Rejected, stale));
        await repo.SaveAsync(new PendingMailboxRegistration(relayId, staleBlocked, TestKey, RegistrationModerationStatus.Blocked, stale));
        await repo.SaveAsync(new PendingMailboxRegistration(PublicIdentityId.New(), otherRelayStale, TestKey, RegistrationModerationStatus.PendingApproval, stale));

        int purged = await pruner.SweepAsync();

        purged.Should().Be(1);
        publisher.PublishedEvents.Should().ContainSingle()
            .Which.Should().BeOfType<RelayPendingRegistrationsPrunedEvent>()
            .Which.PurgedCount.Should().Be(1);

        var remaining = await repo.GetPendingByRelayIdAsync(relayId);
        remaining.Should().ContainSingle()
            .Which.ApplicantIdentityId.Should().Be(freshPending);
        (await repo.GetByApplicantIdentityIdAsync(staleRejected)).Should().NotBeNull("Rejected is a latched decision");
        (await repo.GetByApplicantIdentityIdAsync(staleBlocked)).Should().NotBeNull("Blocked is a latched decision");
        (await repo.GetByApplicantIdentityIdAsync(otherRelayStale)).Should().NotBeNull("prune is scoped to the owning relay");
    }

    [Test]
    public async Task SweepAsync_WhenNothingStale_PurgesNothingAndPublishesNoEvent()
    {
        using var testDb = new SqliteTestDb();
        var relayId = PublicIdentityId.New();
        var repo = new SqlitePendingMailboxRegistrationRepository(new TestDbContextFactory(testDb));
        var t0 = new DateTimeOffset(2026, 1, 8, 12, 0, 0, TimeSpan.Zero);
        var publisher = new FakeEventPublisher();
        var pruner = new RelayPendingRegistrationPruner(
            repo,
            publisher,
            new TestTimeProvider(t0),
            NullLogger<RelayPendingRegistrationPruner>.Instance,
            relayId,
            pendingTtl: TimeSpan.FromDays(7));

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, PublicIdentityId.New(), TestKey, RegistrationModerationStatus.PendingApproval, t0.AddDays(-3)));

        int purged = await pruner.SweepAsync();

        purged.Should().Be(0);
        publisher.PublishedEvents.Should().BeEmpty();
        (await repo.CountPendingByRelayIdAsync(relayId)).Should().Be(1);
    }
}
