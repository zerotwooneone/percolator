namespace Percolator.Application.Connections;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;

/// <summary>
/// Atomic peer teardown: removes a contact and all wire/UX state (channels, messages,
/// ratchet sessions, routing) while retaining identity key pins for re-add detection.
/// </summary>
public interface IPeerDeletionWorkflow
{
    Task<DomainResult> DeletePeerAsync(PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken ct = default);
    Task<DomainResult> BlockPeerAsync(PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken ct = default);
    Task<DomainResult> ClearChannelHistoryAsync(PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default);
}
