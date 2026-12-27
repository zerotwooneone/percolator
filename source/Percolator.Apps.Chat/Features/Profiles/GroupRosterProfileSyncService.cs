using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Percolator.Application.Connections.Events;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Security.Ports;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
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
    private const int MaxConcurrentProfileFetches = 4;
    private static readonly TimeSpan FailedFetchCooldown = TimeSpan.FromSeconds(30);

    private readonly IChannelRepository _channelRepo;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IPeerContactRepository _peerContactRepo;
    private readonly IPeerIdentityKeyPinStore _identityKeyPinStore;
    private readonly IPeerProfileRepository _peerProfileRepo;
    private readonly IProfileDeliveryClient _profileDeliveryClient;
    private readonly IProfileManager _profileManager;
    private readonly IBlobStorageService _blobStorage;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILogger<GroupRosterProfileSyncService> _logger;
    private readonly ConcurrentDictionary<(PublicIdentityId OwnerId, PublicIdentityId MemberId, uint Revision), DateTimeOffset> _failedFetchCooldowns = new();

    public GroupRosterProfileSyncService(
        IChannelRepository channelRepo,
        IRelayDirectory relayDirectory,
        IPeerContactRepository peerContactRepo,
        IPeerIdentityKeyPinStore identityKeyPinStore,
        IPeerProfileRepository peerProfileRepo,
        IProfileDeliveryClient profileDeliveryClient,
        IProfileManager profileManager,
        IBlobStorageService blobStorage,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        IEventPublisher eventPublisher,
        ILogger<GroupRosterProfileSyncService> logger)
    {
        _channelRepo = channelRepo ?? throw new ArgumentNullException(nameof(channelRepo));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _peerContactRepo = peerContactRepo ?? throw new ArgumentNullException(nameof(peerContactRepo));
        _identityKeyPinStore = identityKeyPinStore ?? throw new ArgumentNullException(nameof(identityKeyPinStore));
        _peerProfileRepo = peerProfileRepo ?? throw new ArgumentNullException(nameof(peerProfileRepo));
        _profileDeliveryClient = profileDeliveryClient ?? throw new ArgumentNullException(nameof(profileDeliveryClient));
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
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

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = MaxConcurrentProfileFetches,
            CancellationToken = ct
        };

        await Parallel.ForEachAsync(group.ActiveMembers, parallelOptions, async (member, token) =>
        {
            if (member.Id == localOwnerId || member.ProfileCredential is not { } cred)
            {
                return;
            }

            if (!cred.VerifySignature(group.Id, member.Id, _cryptoEngine))
            {
                _logger.LogWarning("Rejected group member profile credential for {MemberId} in {ChannelId}: invalid signature.", member.Id, channelId);
                return;
            }

            var contact = await _peerContactRepo.GetByPeerIdAsync(localOwnerId, member.Id, token).ConfigureAwait(false);
            if (contact?.PrimaryPublicKey is { } contactKey)
            {
                if (!contactKey.Equals(cred.IdentityPublicKey))
                {
                    _logger.LogWarning("Rejected group member profile credential for {MemberId} in {ChannelId}: contact identity key mismatch.", member.Id, channelId);
                    return;
                }

                var pinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(
                    localOwnerId, member.Id, contactKey, _timeProvider.UtcNow,
                    IdentityTrustDirection.Receiving, token).ConfigureAwait(false);
                if (pinOutcome == IdentityPinOutcome.KeyRotatedNeedsApproval)
                {
                    await _eventPublisher.PublishAsync(new PeerIdentityKeyChangedEvent(
                        localOwnerId, member.Id, _timeProvider.UtcNow), token).ConfigureAwait(false);
                }
            }
            else
            {
                var pinOutcome = await _identityKeyPinStore.VerifyOrPinAsync(
                    localOwnerId, member.Id, cred.IdentityPublicKey, _timeProvider.UtcNow,
                    IdentityTrustDirection.Receiving, token).ConfigureAwait(false);
                if (pinOutcome == IdentityPinOutcome.KeyMismatch)
                {
                    _logger.LogWarning("Rejected group member profile credential for {MemberId} in {ChannelId}: TOFU identity key mismatch.", member.Id, channelId);
                    return;
                }
                if (pinOutcome == IdentityPinOutcome.KeyRotatedNeedsApproval)
                {
                    await _eventPublisher.PublishAsync(new PeerIdentityKeyChangedEvent(
                        localOwnerId, member.Id, _timeProvider.UtcNow), token).ConfigureAwait(false);
                }
            }

            var cached = await _peerProfileRepo.GetByPeerIdAsync(localOwnerId, member.Id, token).ConfigureAwait(false);
            if (cached is not null && cached.Revision >= cred.ProfileRevision)
            {
                return;
            }

            var cooldownKey = (localOwnerId, member.Id, cred.ProfileRevision);
            if (_failedFetchCooldowns.TryGetValue(cooldownKey, out var failedAtUtc) &&
                _timeProvider.UtcNow < failedAtUtc + FailedFetchCooldown)
            {
                return;
            }

            using var profileKey = cred.CopyProfileKey();
            var locator = BlindedProfileLocator.Derive(cred.IdentityPublicKey, profileKey, _cryptoEngine);
            var fetchResult = await _profileDeliveryClient.FetchProfileAsync(relayUri, locator, token).ConfigureAwait(false);
            if (fetchResult.IsFailure)
            {
                _failedFetchCooldowns[cooldownKey] = _timeProvider.UtcNow;
                return;
            }

            uint minRevision = Math.Max(cached?.Revision ?? 0u, cred.ProfileRevision);
            uint hostedRevision = fetchResult.Value.HostedRevision;
            if (hostedRevision < minRevision)
            {
                _logger.LogWarning("Rejected profile rollback for {MemberId} in {ChannelId}: hosted {HostedRevision} < {MinRevision}.", member.Id, channelId, hostedRevision, minRevision);
                return;
            }

            var decryptResult = _profileManager.DecryptProfile(
                fetchResult.Value.Package, profileKey, _cryptoEngine, expectedRevision: hostedRevision);
            if (decryptResult.IsFailure || decryptResult.Value.Revision != hostedRevision)
            {
                _logger.LogWarning("Failed to decrypt profile for {MemberId} in {ChannelId}.", member.Id, channelId);
                return;
            }

            var decrypted = decryptResult.Value;
            await _peerProfileRepo.SaveAsync(new PeerProfileRecord(
                localOwnerId,
                member.Id,
                decrypted.DisplayName,
                decrypted.StatusBio,
                decrypted.AvatarReference,
                hostedRevision,
                _timeProvider.UtcNow), token).ConfigureAwait(false);

            await _peerProfileRepo.SaveSourceSnapshotAsync(new PeerProfileSourceSnapshot(
                localOwnerId,
                member.Id,
                group.RelayEndpoint.Value,
                ProfileSourceType.Relay,
                decrypted,
                locator,
                _timeProvider.UtcNow), ct: token).ConfigureAwait(false);

            if (decrypted.AvatarReference is { } avatarRef)
            {
                if (string.IsNullOrWhiteSpace(avatarRef.RelayEndpointUri))
                {
                    _logger.LogWarning(
                        "Skipped avatar download for {MemberId} in {ChannelId}: avatar RelayEndpointUri was empty.",
                        member.Id,
                        channelId);
                }
                else if (TrustedEndpointValidator.Validate(avatarRef.RelayEndpointUri, group.RelayEndpoint, linkedRelays) != EndpointValidationResult.AllowedTrusted)
                {
                    _logger.LogWarning(
                        "Skipped avatar download for {MemberId} in {ChannelId}: avatar RelayEndpointUri {Endpoint} is not trusted.",
                        member.Id,
                        channelId,
                        avatarRef.RelayEndpointUri);
                }
                else
                {
                    try
                    {
                        var downloadResult = await _blobStorage.DownloadBlobAsync(new BlobDownloadRequest(avatarRef), ct: token).ConfigureAwait(false);
                        if (downloadResult.IsFailure)
                        {
                            _logger.LogWarning(
                                "Avatar download failed for {MemberId} in {ChannelId}: {ErrorCode} - {ErrorDescription}",
                                member.Id,
                                channelId,
                                downloadResult.Error!.Code,
                                downloadResult.Error.Description);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(ex, "Avatar download threw unexpectedly for {MemberId} in {ChannelId}.", member.Id, channelId);
                    }
                }
            }
        }).ConfigureAwait(false);
    }
}
