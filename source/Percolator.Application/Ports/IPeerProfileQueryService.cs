using Percolator.Domain.Identities;

namespace Percolator.Application.Ports;

/// <summary>
/// CQRS read model representing a decrypted peer profile for UI presentation and queries.
/// </summary>
public sealed record PeerProfileReadModel(
    PublicIdentityId PeerId,
    string DisplayName,
    string? StatusBio,
    bool HasAvatar,
    uint Revision,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// CQRS query service port for reading peer profiles.
/// </summary>
public interface IPeerProfileQueryService
{
    Task<PeerProfileReadModel?> GetProfileAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default);
    Task<IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel>> GetProfilesAsync(
        PublicIdentityId ownerIdentityId, IEnumerable<PublicIdentityId> peerIds, CancellationToken ct = default);

    Task<byte[]?> GetAvatarAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default);
}
