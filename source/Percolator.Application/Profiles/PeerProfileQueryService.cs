using Percolator.Application.Ports;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Application.Profiles;

public sealed class PeerProfileQueryService : IPeerProfileQueryService
{
    private readonly IPeerProfileRepository _repository;

    public PeerProfileQueryService(IPeerProfileRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    public async Task<PeerProfileReadModel?> GetProfileAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        var record = await _repository.GetByPeerIdAsync(ownerIdentityId, peerId, ct);
        if (record == null)
        {
            return null;
        }

        return new PeerProfileReadModel(
            record.PeerId,
            record.DisplayName,
            record.StatusBio,
            record.AvatarReference != null,
            record.Revision,
            record.UpdatedAtUtc);
    }

    public async Task<IReadOnlyDictionary<PublicIdentityId, PeerProfileReadModel>> GetProfilesAsync(
        PublicIdentityId ownerIdentityId, IEnumerable<PublicIdentityId> peerIds, CancellationToken ct = default)
    {
        var result = new Dictionary<PublicIdentityId, PeerProfileReadModel>();
        foreach (var peerId in peerIds)
        {
            var profile = await GetProfileAsync(ownerIdentityId, peerId, ct);
            if (profile != null)
            {
                result[peerId] = profile;
            }
        }
        return result;
    }
}
