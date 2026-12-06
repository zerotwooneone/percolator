using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Profiles;

public interface IProfileSyncWorkflow
{
    ValueTask<DomainResult> ShareProfileWithPeerAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        uint revision,
        CancellationToken ct = default);

    ValueTask<DomainResult<int>> BroadcastProfileToActiveContactsAsync(
        PublicIdentityId ownerId,
        uint revision,
        CancellationToken ct = default);
}
