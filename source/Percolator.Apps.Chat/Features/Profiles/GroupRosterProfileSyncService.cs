using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Security.Ports;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;
using Percolator.PluginSdk.Security;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Profiles;

public interface IGroupRosterProfileSyncService
{
    ValueTask SyncGroupMemberProfilesAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        CancellationToken ct = default);
}

public sealed class GroupRosterProfileSyncService : IGroupRosterProfileSyncService
{
    private readonly IChannelRepository _channelRepo;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IPeerContactRepository _peerContactRepo;
    private readonly IPeerDeviceRegistrationStore _deviceRegistrationStore;
    private readonly IPeerProfileRepository _peerProfileRepo;
    private readonly IProfileDeliveryClient _profileDeliveryClient;
    private readonly IProfileManager _profileManager;
    private readonly IBlobStorageService _blobStorage;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ILogger<GroupRosterProfileSyncService> _logger;

    public GroupRosterProfileSyncService(
        IChannelRepository channelRepo,
        IRelayDirectory relayDirectory,
        IPeerContactRepository peerContactRepo,
        IPeerDeviceRegistrationStore deviceRegistrationStore,
        IPeerProfileRepository peerProfileRepo,
        IProfileDeliveryClient profileDeliveryClient,
        IProfileManager profileManager,
        IBlobStorageService blobStorage,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        ILogger<GroupRosterProfileSyncService> logger)
    {
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _peerContactRepo = peerContactRepo ?? throw new ArgumentNullException(nameof(peerContactRepo));
        _deviceRegistrationStore = deviceRegistrationStore ?? throw new ArgumentNullException(nameof(deviceRegistrationStore));
        _peerProfileRepo = peerProfileRepo ?? throw new ArgumentNullException(nameof(peerProfileRepo));
        _profileDeliveryClient = profileDeliveryClient ?? throw new ArgumentNullException(nameof(profileDeliveryClient));
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask SyncGroupMemberProfilesAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        CancellationToken ct = default)
    {
        var group = await _channelRepo.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
        if (group?.RelayEndpoint is null)
        {
            return;
        }

        var linkedRelays = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .Where(r => r.EnabledOwnerIdentityIds.Contains(localOwnerId))
            .Select(r => r.Endpoint)
            .ToArray();

        if (!linkedRelays.Contains(group.RelayEndpoint))
        {
            _logger.LogWarning("Skipped group roster profile sync for channel {ChannelId}: relay endpoint is not trusted.", channelId);
            return;
        }

        var relayUri = group.RelayEndpoint.ToUri();

        foreach (var member in group.ActiveMembers)
        {
            if (member.Id == localOwnerId || member.ProfileCredential is not { } cred)
            {
                continue;
            }

            if (!cred.VerifySignature(group.Id, member.Id, _cryptoEngine))
            {
                _logger.LogWarning("Rejected group member profile credential for {MemberId} in {ChannelId}: invalid signature.", member.Id, channelId);
                continue;
            }

            var pinnedKey = (await _peerContactRepo.GetByPeerIdAsync(localOwnerId, member.Id, ct).ConfigureAwait(false))?.PrimaryPublicKey
                ?? await _deviceRegistrationStore.GetIdentityKeyAsync(member.Id, ct).ConfigureAwait(false);
            if (pinnedKey is not null && !pinnedKey.Equals(cred.IdentityPublicKey))
            {
                _logger.LogWarning("Rejected group member profile credential for {MemberId} in {ChannelId}: identity key mismatch.", member.Id, channelId);
                continue;
            }

            var cached = await _peerProfileRepo.GetByPeerIdAsync(member.Id, ct).ConfigureAwait(false);
            if (cached is not null && cached.Revision >= cred.ProfileRevision)
            {
                continue;
            }

            using var profileKey = cred.CopyProfileKey();
            var locator = BlindedProfileLocator.Derive(cred.IdentityPublicKey, profileKey, _cryptoEngine);
            var fetchResult = await _profileDeliveryClient.FetchProfileAsync(relayUri, locator, ct).ConfigureAwait(false);
            if (fetchResult.IsFailure)
            {
                continue;
            }

            uint minRevision = Math.Max(cached?.Revision ?? 0u, cred.ProfileRevision);
            uint hostedRevision = fetchResult.Value.HostedRevision;
            if (hostedRevision < minRevision)
            {
                _logger.LogWarning("Rejected profile rollback for {MemberId} in {ChannelId}: hosted {HostedRevision} < {MinRevision}.", member.Id, channelId, hostedRevision, minRevision);
                continue;
            }

            var decryptResult = _profileManager.DecryptProfile(
                fetchResult.Value.Package, profileKey, _cryptoEngine, expectedRevision: hostedRevision);
            if (decryptResult.IsFailure || decryptResult.Value.Revision != hostedRevision)
            {
                _logger.LogWarning("Failed to decrypt profile for {MemberId} in {ChannelId}.", member.Id, channelId);
                continue;
            }

            var decrypted = decryptResult.Value;
            await _peerProfileRepo.SaveAsync(new PeerProfileRecord(
                member.Id,
                decrypted.DisplayName,
                decrypted.StatusBio,
                decrypted.AvatarReference,
                hostedRevision,
                _timeProvider.UtcNow), ct).ConfigureAwait(false);

            await _peerProfileRepo.SaveSourceSnapshotAsync(new PeerProfileSourceSnapshot(
                member.Id,
                group.RelayEndpoint.Value,
                ProfileSourceType.Relay,
                decrypted,
                locator,
                _timeProvider.UtcNow), ct: ct).ConfigureAwait(false);

            if (decrypted.AvatarReference is { } avatarRef &&
                (string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri) ||
                 TrustedEndpointValidator.Validate(avatarRef.RelayEndpointUri, group.RelayEndpoint, linkedRelays) == EndpointValidationResult.AllowedTrusted))
            {
                try
                {
                    await _blobStorage.DownloadBlobAsync(new BlobDownloadRequest(avatarRef), ct: ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                }
            }
        }
    }
}
