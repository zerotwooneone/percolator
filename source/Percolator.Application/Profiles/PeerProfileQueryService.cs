using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;
using Percolator.PluginSdk.Security;

namespace Percolator.Application.Profiles;

public sealed class PeerProfileQueryService : IPeerProfileQueryService
{
    private const int MaxAvatarBytes = 512 * 1024;
    private static readonly byte[] PngMagic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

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

    public async Task<byte[]?> GetAvatarAsync(PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        var record = await _repository.GetByPeerIdAsync(ownerIdentityId, peerId, ct).ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        if (record.AvatarReference is { } avatarRef &&
            !string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri) &&
            avatarRef.PlaintextSizeBytes <= MaxAvatarBytes &&
            _blobStorage.IsCachedLocally(avatarRef.Id))
        {
            // Cache-only read path: IsCachedLocally guarantees DownloadBlobAsync takes the
            // local fast path (BlobStorageService.cs:199-202). A CQRS read must never dial the
            // network — cold misses rely on the ingest-time download having succeeded.
            var linkedRelays = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
                .Where(entry => entry.LinkedOwnerIdentityIds.Contains(ownerIdentityId))
                .Select(entry => entry.Endpoint)
                .ToArray();

            if (TrustedEndpointValidator.Validate(avatarRef.RelayEndpointUri, channelRelayEndpoint: null, linkedRelays)
                == EndpointValidationResult.AllowedTrusted)
            {
                var download = await _blobStorage.DownloadBlobAsync(new BlobDownloadRequest(avatarRef), ct: ct).ConfigureAwait(false);
                if (download.IsSuccess)
                {
                    var bytes = await ReadCappedPngAsync(download.Value!, ct).ConfigureAwait(false);
                    if (bytes is not null)
                    {
                        return bytes;
                    }
                }
            }
            else
            {
                _logger.LogWarning(
                    "Skipped avatar fetch for {PeerId}: avatar RelayEndpointUri {Endpoint} is not trusted.",
                    peerId, avatarRef.RelayEndpointUri);
            }
        }

        // Inline-avatar fallback: snapshot metadata at the record's revision already persists
        // Metadata.AvatarBytes via PeerProfileMetadataStorageSerializer.
        var snapshots = await _repository.GetSourceSnapshotsAsync(ownerIdentityId, peerId, ct).ConfigureAwait(false);
        var inline = snapshots
            .Where(s => s.Metadata.Revision == record.Revision)
            .Select(s => s.Metadata.AvatarBytes)
            .FirstOrDefault(b => b is { Length: > 0 and <= MaxAvatarBytes } && HasPngMagic(b));

        return inline;
    }

    public async Task<(bool RequiresConsent, string? UntrustedEndpointUri)> CheckUntrustedAvatarStatusAsync(
        PublicIdentityId ownerIdentityId, PublicIdentityId peerId, CancellationToken ct = default)
    {
        var record = await _repository.GetByPeerIdAsync(ownerIdentityId, peerId, ct).ConfigureAwait(false);
        if (record?.AvatarReference is not { } avatarRef || string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri))
        {
            return (false, null);
        }

        if (_blobStorage.IsCachedLocally(avatarRef.Id))
        {
            return (false, null);
        }

        var linkedRelays = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .Where(entry => entry.LinkedOwnerIdentityIds.Contains(ownerIdentityId))
            .Select(entry => entry.Endpoint)
            .ToArray();

        return TrustedEndpointValidator.Validate(avatarRef.RelayEndpointUri, channelRelayEndpoint: null, linkedRelays)
            == EndpointValidationResult.AllowedTrusted
            ? (false, null)
            : (true, avatarRef.RelayEndpointUri);
    }

    private static async Task<byte[]?> ReadCappedPngAsync(BlobDownloadResult result, CancellationToken ct)
    {
        await using var stream = result.ContentStream;

        if (result.ContentLength <= 0 || result.ContentLength > MaxAvatarBytes)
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
            if (total > MaxAvatarBytes)
            {
                return null;
            }
            await ms.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        var bytes = ms.ToArray();
        return HasPngMagic(bytes) ? bytes : null;
    }

    private static bool HasPngMagic(byte[] bytes) =>
        bytes.Length >= PngMagic.Length && bytes.AsSpan(0, PngMagic.Length).SequenceEqual(PngMagic);
}
