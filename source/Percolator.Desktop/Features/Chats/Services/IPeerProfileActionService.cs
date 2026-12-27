// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;

/// <summary>
/// Peer-profile read/consent actions for the chat surface ([VM-003], [HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK]) —
/// scoped application ports stay behind per-call scope resolution so no ViewModel holds
/// a store, repository, or service-provider reference.
/// </summary>
public interface IPeerProfileActionService
{
    /// <summary>Batch read of peer profiles for author-avatar enrichment.</summary>
    Task<IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel>> GetProfilesAsync(
        PublicIdentityId ownerIdentityId, IEnumerable<PublicIdentityId> peerIds, CancellationToken ct = default);

    /// <summary>Whether downloading the peer's avatar requires explicit user consent.</summary>
    Task<(bool RequiresConsent, string? UntrustedEndpointUri)> CheckUntrustedAvatarStatusAsync(
        PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default);

    /// <summary>Fetches an untrusted-endpoint avatar after explicit user consent.</summary>
    Task<DomainResult> FetchConsentedUntrustedAvatarAsync(
        PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default);
}
