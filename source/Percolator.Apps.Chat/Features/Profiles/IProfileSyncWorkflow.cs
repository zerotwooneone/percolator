using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Profiles;

public sealed record PublishOwnProfileCommand(
    PublicIdentityId OwnerId,
    string DisplayName,
    bool UpdateStatusBio = false,
    StatusBio? StatusBio = null,
    bool UpdateAvatar = false,
    AvatarPng? Avatar = null,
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

    /// <summary>
    /// Downloads a peer avatar hosted on an unlinked (untrusted) relay after explicit user
    /// consent ([HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK]) and republishes the peer-profile event
    /// so caches/UI refresh.
    /// </summary>
    ValueTask<DomainResult> FetchConsentedUntrustedAvatarAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        CancellationToken ct = default);
}
