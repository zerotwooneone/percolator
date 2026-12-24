using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Profiles;

public sealed record PublishOwnProfileCommand(
    PublicIdentityId OwnerId,
    string DisplayName,
    bool UpdateStatusBio = false,
    string? StatusBio = null,
    bool UpdateAvatar = false,
    byte[]? AvatarPngBytes = null,
    bool AdvanceRevision = true);

public interface IProfileSyncWorkflow
{
    ValueTask<DomainResult<uint>> PublishOwnProfileAsync(
        PublishOwnProfileCommand command,
        CancellationToken ct = default);

    ValueTask<DomainResult> ShareProfileWithPeerAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        uint revision,
        Percolator.Domain.Delivery.ValueObjects.RelayEndpoint? relayEndpoint = null,
        CancellationToken ct = default);

    ValueTask<DomainResult<int>> BroadcastProfileToActiveContactsAsync(
        PublicIdentityId ownerId,
        uint revision,
        CancellationToken ct = default);
}
