using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Identities;

namespace Percolator.PluginSdk.Events;

/// <summary>
/// Published after a locally-initiated group mutation commits to the relay and persists
/// locally (post-<c>CommitGroupMutationAsync</c>). Carries the ledger mutation kind so UI
/// surfaces can reload conversation state for renames, avatar/description edits, role and
/// member changes. Inbound mutations surface through
/// <see cref="GroupRosterSynchronizedApplicationEvent"/> instead.
/// </summary>
public sealed record GroupStateChangedApplicationEvent(
    ChannelId ChannelId,
    PublicIdentityId LocalOwnerId,
    EpochNumber Epoch,
    GroupLedgerMutationKind MutationKind,
    DateTimeOffset OccurredOnUtc) : IApplicationEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
}
