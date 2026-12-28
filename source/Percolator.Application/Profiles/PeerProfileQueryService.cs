using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Application.Profiles;

/// <summary>
/// Pure SQLite read surface for peer-profile metadata — registered singleton: every
/// dependency is itself a singleton (<see cref="IPeerProfileRepository"/> rides
/// <c>IDbContextFactory</c>). Blob/network avatar reads live on the scoped
/// <see cref="PeerAvatarQueryService"/> (<c>IBlobStorageService</c> is Scoped).
/// </summary>
public sealed class PeerProfileQueryService : IPeerProfileQueryService
{
    private readonly IPeerProfileRepository _repository;
    private readonly ILogger<PeerProfileQueryService> _logger;

    public PeerProfileQueryService(
        IPeerProfileRepository repository,
        ILogger<PeerProfileQueryService> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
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
        var distinctIds = peerIds.Distinct().ToArray();
        var records = await _repository.GetByPeerIdsAsync(ownerIdentityId, distinctIds, ct).ConfigureAwait(false);
        var result = new Dictionary<PublicIdentityId, PeerProfileReadModel>(records.Count);
        foreach (var (peerId, record) in records)
        {
            result[peerId] = new PeerProfileReadModel(
                record.PeerId,
                record.DisplayName,
                record.StatusBio,
                record.AvatarReference != null,
                record.Revision,
                record.UpdatedAtUtc);
        }
        return result;
    }
}
