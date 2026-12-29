namespace Percolator.Application.Tests.Hosting;

using System.Reflection;
using Percolator.Application.Hosting;

[TestFixture]
public sealed class RelayOpsSnapshotContractTests
{
    // The privacy whitelist: only host-wide aggregate counters may exist on the
    // contract — no per-identity, per-mailbox, per-swarm, or per-IP fields.
    private static readonly string[] WhitelistedAggregateFields =
    [
        nameof(RelayOpsSnapshot.ActivePipeCount),
        nameof(RelayOpsSnapshot.PendingPipeCount),
        nameof(RelayOpsSnapshot.ActiveSwarmCount),
        nameof(RelayOpsSnapshot.NotificationSubscriberCount),
        nameof(RelayOpsSnapshot.QueuedEnvelopeTotal),
        nameof(RelayOpsSnapshot.DroppedLivePushCount),
        nameof(RelayOpsSnapshot.RateLimitedDropCount),
        nameof(RelayOpsSnapshot.DbPoolWaitCount),
    ];

    [Test]
    public void Snapshot_CarriesOnlyWhitelistedAggregateCounters()
    {
        typeof(RelayOpsSnapshot)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .Should()
            .BeEquivalentTo(WhitelistedAggregateFields);
    }

    [Test]
    public void Snapshot_FieldsArePlainAggregateNumbers()
    {
        typeof(RelayOpsSnapshot)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Should()
            .OnlyContain(p => p.PropertyType == typeof(int) || p.PropertyType == typeof(long));
    }

    [Test]
    public void Port_ExposesOnlyACaptureMethod()
    {
        var methods = typeof(IRelayOpsSnapshot)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance);

        methods.Should().ContainSingle();
        methods[0].Name.Should().Be(nameof(IRelayOpsSnapshot.Capture));
        methods[0].ReturnType.Should().Be(typeof(RelayOpsSnapshot));
        methods[0].GetParameters().Should().BeEmpty();
    }
}
