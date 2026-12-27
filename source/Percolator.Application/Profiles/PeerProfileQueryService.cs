using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;
using Percolator.PluginSdk.Security;

namespace Percolator.Application.Profiles;

public sealed class PeerProfileQueryService : IPeerProfileQueryService
{
    private readonly IPeerProfileRepository _repository;
    private readonly IBlobStorageService _blobStorage;
    private readonly IRelayDirectory _relayDirectory;
    private readonly ILogger<PeerProfileQueryService> _logger;

    public PeerProfileQueryService(
        IPeerProfileRepository repository,
        IBlobStorageService blobStorage,
        IRelayDirectory relayDirectory,
        ILogger<PeerProfileQueryService> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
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

    public async Task<AvatarPng?> GetAvatarAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        var record = await _repository.GetByPeerIdAsync(ownerIdentityId, peerId, ct).ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        if (record.AvatarReference is { } avatarRef &&
            !string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri) &&
            avatarRef.PlaintextSizeBytes <= AvatarPng.MaxBytes &&
            _blobStorage.IsCachedLocally(avatarRef.Id))
        {
            // Cache-only read path: IsCachedLocally guarantees DownloadBlobAsync takes the
            // local fast path (BlobStorageService.cs:199-202). A CQRS read must never dial the
            // network — cold misses rely on the ingest-time download having succeeded.
            // Endpoint trust gates network egress only; a blob already on disk implies prior
            // trusted ingest or explicit user consent (FetchConsentedUntrustedAvatarAsync),
            // so re-validating the URI here would deadlock consented avatars.
            var download = await _blobStorage.DownloadBlobAsync(new BlobDownloadRequest(avatarRef), ct: ct).ConfigureAwait(false);
            if (download.IsSuccess)
            {
                var avatar = await ReadCappedPngAsync(download.Value!, ct).ConfigureAwait(false);
                if (avatar is not null)
                {
                    return avatar;
                }
            }
        }

        // Inline-avatar fallback: snapshot metadata at the record's revision already persists
        // Metadata.AvatarBytes via PeerProfileMetadataStorageSerializer.
        var snapshots = await _repository.GetSourceSnapshotsAsync(ownerIdentityId, peerId, ct).ConfigureAwait(false);
        foreach (var b in snapshots
            .Where(s => s.Metadata.Revision == record.Revision)
            .Select(s => s.Metadata.AvatarBytes))
        {
            if (b is not null && AvatarPng.Create(b) is { IsSuccess: true } created)
            {
                return created.Value;
            }
        }

        return null;
    }

    public async Task<AvatarConsentStatus> CheckUntrustedAvatarStatusAsync(
        PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        var record = await _repository.GetByPeerIdAsync(ownerIdentityId, peerId, ct).ConfigureAwait(false);
        if (record?.AvatarReference is not { } avatarRef || string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri))
        {
            return AvatarConsentStatus.NotRequired;
        }

        if (_blobStorage.IsCachedLocally(avatarRef.Id))
        {
            return AvatarConsentStatus.NotRequired;
        }

        var linkedRelays = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .Where(entry => entry.LinkedOwnerIdentityIds.Contains(ownerIdentityId))
            .Select(entry => entry.Endpoint)
            .ToArray();

        if (TrustedEndpointValidator.Validate(avatarRef.RelayEndpointUri, channelRelayEndpoint: null, linkedRelays)
            == EndpointValidationResult.AllowedTrusted)
        {
            return AvatarConsentStatus.NotRequired;
        }

        return new AvatarConsentStatus(
            RequiresConsent: true,
            UntrustedEndpointUri: Uri.TryCreate(avatarRef.RelayEndpointUri, UriKind.Absolute, out var uri) ? uri : null);
    }

    private static async Task<AvatarPng?> ReadCappedPngAsync(BlobDownloadResult result, CancellationToken ct)
    {
        await using var stream = result.ContentStream;

        if (result.ContentLength <= 0 || result.ContentLength > AvatarPng.MaxBytes)
        {
            return null;
        }

        using var ms = new MemoryStream();
        var buffer = new byte[64 * 1024];
        var total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > AvatarPng.MaxBytes)
            {
                return null;
            }
            await ms.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        var avatar = AvatarPng.Create(ms.ToArray());
        return avatar.IsSuccess ? avatar.Value : null;
    }
}
