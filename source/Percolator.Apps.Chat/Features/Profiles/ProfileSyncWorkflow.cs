using Microsoft.Extensions.Logging;
using Percolator.Application.Delivery.Ports;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Application.Ports;
using Percolator.Application.Profiles.Events;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Features.Profiles;

public sealed class ProfileSyncWorkflow : IProfileSyncWorkflow
{
    private readonly IPeerContactRepository _contactRepository;
    private readonly IChannelRepository _channelRepository;
    private readonly IRelayDirectory _relayDirectory;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IChatService _chatService;
    private readonly ILocalDeviceContext _localDeviceContext;
    private readonly IGroupLifecycleService _groupLifecycleService;
    private readonly IIdentityProfileRepository _identityProfileRepo;
    private readonly IBlobCryptoService _blobCryptoService;
    private readonly IRelayBlobClient _relayBlobClient;
    private readonly IUploadFormClient _uploadFormClient;
    private readonly IProfileManager _profileManager;
    private readonly IProfileDeliveryClient _profileDeliveryClient;
    private readonly IPeerProfileRepository _peerProfileRepository;
    private readonly IBlobStorageService _blobStorage;
    private readonly IEventPublisher _eventPublisher;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ILogger<ProfileSyncWorkflow> _logger;

    public ProfileSyncWorkflow(
        IPeerContactRepository contactRepository,
        IChannelRepository channelRepository,
        IRelayDirectory relayDirectory,
        ILocalIdentityKeyStore identityKeyStore,
        ICryptoEngine cryptoEngine,
        IChatService chatService,
        ILocalDeviceContext localDeviceContext,
        IGroupLifecycleService groupLifecycleService,
        IIdentityProfileRepository identityProfileRepo,
        IBlobCryptoService blobCryptoService,
        IRelayBlobClient relayBlobClient,
        IUploadFormClient uploadFormClient,
        IProfileManager profileManager,
        IProfileDeliveryClient profileDeliveryClient,
        IPeerProfileRepository peerProfileRepository,
        IBlobStorageService blobStorage,
        IEventPublisher eventPublisher,
        IDateTimeProvider timeProvider,
        ILogger<ProfileSyncWorkflow> logger)
    {
        _contactRepository = contactRepository ?? throw new ArgumentNullException(nameof(contactRepository));
        _channelRepository = channelRepository ?? throw new ArgumentNullException(nameof(channelRepository));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _chatService = chatService ?? throw new ArgumentNullException(nameof(chatService));
        _localDeviceContext = localDeviceContext ?? throw new ArgumentNullException(nameof(localDeviceContext));
        _groupLifecycleService = groupLifecycleService ?? throw new ArgumentNullException(nameof(groupLifecycleService));
        _identityProfileRepo = identityProfileRepo ?? throw new ArgumentNullException(nameof(identityProfileRepo));
        _blobCryptoService = blobCryptoService ?? throw new ArgumentNullException(nameof(blobCryptoService));
        _relayBlobClient = relayBlobClient ?? throw new ArgumentNullException(nameof(relayBlobClient));
        _uploadFormClient = uploadFormClient ?? throw new ArgumentNullException(nameof(uploadFormClient));
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _profileDeliveryClient = profileDeliveryClient ?? throw new ArgumentNullException(nameof(profileDeliveryClient));
        _peerProfileRepository = peerProfileRepository ?? throw new ArgumentNullException(nameof(peerProfileRepository));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask<DomainResult<uint>> PublishOwnProfileAsync(
        PublishOwnProfileCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var profile = await _identityProfileRepo.GetByIdAsync(command.OwnerId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return DomainResult<uint>.Failure(new DomainError("PROFILE_NOT_FOUND", "Identity profile was not found."));
        }

        var trimmedName = command.DisplayName.Trim();
        // Local vault is the source of truth for bio/avatar — non-updated fields resolve
        // from the persisted IdentityProfile rather than the remote profile slot.
        var effectiveBio = command.UpdateStatusBio ? command.StatusBio : profile.StatusBio;
        var effectiveAvatar = command.UpdateAvatar ? command.Avatar : profile.AvatarPng;

        var updateRes = profile.UpdateProfileDetails(trimmedName, effectiveBio, effectiveAvatar);
        if (updateRes.IsFailure)
        {
            return DomainResult<uint>.Failure(updateRes.Error!);
        }

        var linkedRelays = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .Where(entry => entry.LinkedOwnerIdentityIds.Contains(command.OwnerId))
            .ToArray();
        if (linkedRelays.Length == 0)
        {
            // Unlinked-safe path: persist locally and signal UI; no relay publish attempted.
            if (command.AdvanceRevision)
            {
                profile.AdvanceProfileRevision();
            }

            await _identityProfileRepo.SaveAsync(profile, ct).ConfigureAwait(false);
            await _eventPublisher.PublishAsync(
                new LocalPersonaProfileUpdatedEvent(
                    profile.Id, profile.DisplayName, profile.StatusBio?.Value, profile.ProfileRevision, _timeProvider.UtcNow),
                ct).ConfigureAwait(false);
            return DomainResult<uint>.Success(profile.ProfileRevision);
        }

        using var profileKey = await _identityKeyStore.GetProfileKeyAsync(command.OwnerId, ct).ConfigureAwait(false);
        var pubKey = await _identityKeyStore.GetIdentityPublicKeyAsync(command.OwnerId, ct).ConfigureAwait(false);
        using var privKey = await _identityKeyStore.GetIdentityPrivateKeyAsync(command.OwnerId, ct).ConfigureAwait(false);
        if (profileKey is null || pubKey is null || privKey is null)
        {
            return DomainResult<uint>.Failure(new DomainError("PROFILE_KEYS_MISSING", "Identity or profile key is missing for owner."));
        }

        uint targetRevision = command.AdvanceRevision ? profile.ProfileRevision + 1u : profile.ProfileRevision;
        DateTimeOffset expiresAtUtc = _timeProvider.UtcNow.AddDays(30);
        var locator = BlindedProfileLocator.Derive(pubKey, profileKey, _cryptoEngine);

        var writeToken = ProfileWriteToken.Derive(privKey, profileKey, _cryptoEngine);

        foreach (var relay in linkedRelays)
        {
            BlobReference? effectiveAvatarRef = null;

            if (effectiveAvatar is { Length: > 0 } avatar)
            {
                using var pngStream = new MemoryStream(avatar.ToArray());
                var encAvatarResult = await _blobCryptoService.EncryptAndPackageAsync(pngStream, "image/png", ct).ConfigureAwait(false);
                if (encAvatarResult.IsFailure)
                {
                    return DomainResult<uint>.Failure(encAvatarResult.Error!);
                }

                var tokensRes = await _relayDirectory.GetMailboxTokensAsync(
                    command.OwnerId, _localDeviceContext.LocalDeviceId, relay.RelayIdentityId, ct).ConfigureAwait(false);
                if (tokensRes.IsFailure)
                {
                    return DomainResult<uint>.Failure(tokensRes.Error!);
                }

                var pkg = encAvatarResult.Value!;
                var avatarBlobId = BlobId.FromSha256(pkg.CiphertextSha256);
                var formResult = await _uploadFormClient.GetUploadFormAsync(
                    relay.Endpoint,
                    new RelayDeviceAccountId(command.OwnerId, _localDeviceContext.LocalDeviceId),
                    tokensRes.Value!.DrainToken,
                    pkg.CiphertextStream.Length,
                    ct).ConfigureAwait(false);
                if (formResult.IsFailure)
                {
                    return DomainResult<uint>.Failure(formResult.Error!);
                }

                var uploadBlobResult = await _relayBlobClient.UploadBlobAsync(
                    relay.Endpoint.ToUri(),
                    avatarBlobId,
                    pkg.CiphertextStream,
                    Percolator.Domain.Channels.ValueObjects.ChannelId.New(),
                    formResult.Value!,
                    ct: ct).ConfigureAwait(false);
                if (uploadBlobResult.IsFailure)
                {
                    return DomainResult<uint>.Failure(uploadBlobResult.Error!);
                }

                effectiveAvatarRef = new BlobReference
                {
                    Id = avatarBlobId,
                    CiphertextSha256 = pkg.CiphertextSha256,
                    EncryptionKey = pkg.EncryptionKey,
                    BaseNonce = pkg.BaseNonce,
                    PlaintextSizeBytes = avatar.Length,
                    CiphertextSizeBytes = pkg.CiphertextStream.Length,
                    MimeType = "image/png",
                    ExpiresAtUtc = expiresAtUtc,
                    StorageMode = BlobStorageMode.PublicRelayBlob,
                    RelayEndpointUri = relay.Endpoint.ToUri().ToString()
                };
            }

            // When the avatar lives as a blob reference, keep raw PNG bytes out of the
            // encrypted profile slot so it does not duplicate up to 512 KiB alongside
            // the blob pointer (AvatarPng stays persisted locally on IdentityProfile).
            var metadata = new ProfileMetadata(
                trimmedName,
                effectiveAvatarRef is null ? effectiveAvatar?.ToArray() : null,
                effectiveBio?.Value,
                targetRevision,
                effectiveAvatarRef);
            var uploadRes = await UploadProfileToRelayAsync(
                relay, command.OwnerId, locator, writeToken, profileKey, metadata, targetRevision, expiresAtUtc, ct).ConfigureAwait(false);
            if (uploadRes.IsFailure)
            {
                return DomainResult<uint>.Failure(uploadRes.Error!);
            }
        }

        if (command.AdvanceRevision)
        {
            profile.AdvanceProfileRevision();
        }

        await _identityProfileRepo.SaveAsync(profile, ct).ConfigureAwait(false);
        await _eventPublisher.PublishAsync(
            new LocalPersonaProfileUpdatedEvent(
                profile.Id, profile.DisplayName, profile.StatusBio?.Value, profile.ProfileRevision, _timeProvider.UtcNow),
            ct).ConfigureAwait(false);
        await BroadcastProfileToActiveContactsAsync(command.OwnerId, profile.ProfileRevision, ct).ConfigureAwait(false);
        return DomainResult<uint>.Success(profile.ProfileRevision);
    }

    /// <summary>
    /// Consented fetch of a peer avatar hosted on a relay the owner is not linked to
    /// ([HAZ-UNTRUSTED-PEER-ENDPOINT-LEAK] — the caller obtained explicit user consent).
    /// </summary>
    public async ValueTask<DomainResult> FetchConsentedUntrustedAvatarAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        CancellationToken ct = default)
    {
        var record = await _peerProfileRepository.GetByPeerIdAsync(ownerId, peerId, ct).ConfigureAwait(false);
        if (record?.AvatarReference is not { } avatarRef)
        {
            return DomainResult.Failure(new DomainError("AVATAR_NOT_FOUND", "Peer profile has no avatar reference to fetch."));
        }

        var download = await _blobStorage.DownloadBlobAsync(new BlobDownloadRequest(avatarRef), ct: ct).ConfigureAwait(false);
        if (download.IsFailure)
        {
            return DomainResult.Failure(download.Error);
        }

        await _eventPublisher.PublishAsync(
            new PeerProfileUpdatedApplicationEvent(ownerId, peerId, record.Revision, _timeProvider.UtcNow),
            ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    private async Task<DomainResult> UploadProfileToRelayAsync(
        RelayDirectoryEntry relay,
        PublicIdentityId ownerId,
        BlindedProfileLocator locator,
        ProfileWriteToken writeToken,
        ProfileKey profileKey,
        ProfileMetadata metadata,
        uint targetRevision,
        DateTimeOffset expiresAtUtc,
        CancellationToken ct)
    {
        var tokensRes = await _relayDirectory.GetMailboxTokensAsync(
            ownerId, _localDeviceContext.LocalDeviceId, relay.RelayIdentityId, ct).ConfigureAwait(false);
        if (tokensRes.IsFailure)
        {
            return DomainResult.Failure(tokensRes.Error!);
        }

        var tokens = tokensRes.Value!;
        var encryptRes = _profileManager.EncryptProfile(metadata, profileKey, _cryptoEngine);
        if (encryptRes.IsFailure)
        {
            return DomainResult.Failure(encryptRes.Error!);
        }

        var profilePkg = encryptRes.Value!;
        var uploadFormRes = await _uploadFormClient.GetUploadFormAsync(
            relay.Endpoint,
            new RelayDeviceAccountId(ownerId, _localDeviceContext.LocalDeviceId),
            tokens.DrainToken,
            Math.Max(profilePkg.Ciphertext.Length + 64L, 2048L),
            ct).ConfigureAwait(false);
        if (uploadFormRes.IsFailure)
        {
            return DomainResult.Failure(uploadFormRes.Error!);
        }

        return await _profileDeliveryClient.UploadProfileAsync(
            relay.Endpoint.ToUri(),
            locator,
            writeToken,
            uploadFormRes.Value!,
            profilePkg,
            targetRevision,
            expiresAtUtc,
            ct).ConfigureAwait(false);
    }

    public async ValueTask<DomainResult> ShareProfileWithPeerAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        uint revision,
        RelayEndpoint? relayEndpoint = null,
        CancellationToken ct = default)
    {
        return await ShareProfileWithPeerCoreAsync(
            ownerId, peerId, revision, relayEndpoint,
            await ListOwnerRelaysAsync(ownerId, ct).ConfigureAwait(false),
            ct).ConfigureAwait(false);
    }

    private async Task<RelayDirectoryEntry[]> ListOwnerRelaysAsync(PublicIdentityId ownerId, CancellationToken ct)
        => (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .Where(r => r.LinkedOwnerIdentityIds.Contains(ownerId))
            .ToArray();

    private async ValueTask<DomainResult> ShareProfileWithPeerCoreAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        uint revision,
        RelayEndpoint? relayEndpoint,
        RelayDirectoryEntry[] ownerRelays,
        CancellationToken ct)
    {
        var profileKey = await _identityKeyStore.GetProfileKeyAsync(ownerId, ct).ConfigureAwait(false);
        var pubKey = await _identityKeyStore.GetIdentityPublicKeyAsync(ownerId, ct).ConfigureAwait(false);
        if (profileKey == null || pubKey == null)
        {
            return DomainResult.Failure(new DomainError("PROFILE_KEYS_MISSING", "Identity or profile key is missing for owner."));
        }

        PublicIdentityId? relayIdentityId = null;
        if (relayEndpoint != null)
        {
            relayIdentityId = ownerRelays
                .FirstOrDefault(entry => entry.Endpoint == relayEndpoint)
                ?.RelayIdentityId;
            if (!relayIdentityId.HasValue)
            {
                return DomainResult.Failure(new DomainError("RELAY_NOT_FOUND", "No linked relay matches the supplied endpoint."));
            }
        }

        var directChannel = relayEndpoint != null
            ? await _channelRepository.GetDirectByIdAsync(
                Percolator.Domain.Channels.ValueObjects.ChannelId.DeterministicForDirect(ownerId, peerId, relayIdentityId!.Value),
                ct).ConfigureAwait(false)
            : await _channelRepository.GetDirectByPeerAsync(ownerId, peerId, ct).ConfigureAwait(false);
        if (directChannel == null)
        {
            return DomainResult.Failure(new DomainError("DIRECT_CHANNEL_NOT_FOUND", "No direct channel exists for peer."));
        }

        if (directChannel.RelayEndpoint == null)
        {
            return DomainResult.Failure(new DomainError("RELAY_ENDPOINT_MISSING", "Direct channel has no relay endpoint."));
        }

        var relay = directChannel.RelayIdentityId is { } channelRelayId
            ? ownerRelays.FirstOrDefault(r => r.RelayIdentityId == channelRelayId)
            : ownerRelays.FirstOrDefault(r => r.Endpoint == directChannel.RelayEndpoint);
        if (relay == null)
        {
            return DomainResult.Failure(new DomainError("RELAY_NOT_FOUND", "No linked relay matches the direct channel endpoint."));
        }

        var triadResult = await _relayDirectory.GetMailboxTokensAsync(ownerId, _localDeviceContext.LocalDeviceId, relay.RelayIdentityId, ct).ConfigureAwait(false);
        if (!triadResult.IsSuccess || triadResult.Value == null)
        {
            return DomainResult.Failure(triadResult.Error);
        }

        var blindedLocator = BlindedProfileLocator.Derive(pubKey, profileKey, _cryptoEngine);
        var cmd = new ShareProfileCapabilityCommand(
            directChannel.Id,
            ownerId,
            peerId,
            _localDeviceContext.LocalDeviceId,
            profileKey,
            blindedLocator,
            revision,
            DeliveryRoute.RelayedOneToOne,
            AuthorPublicKey: pubKey,
            SourceEndpoint: directChannel.RelayEndpoint.Value,
            SourceType: ProfileSourceType.Relay);
        return await _chatService.ShareProfileCapabilityAsync(cmd, ct).ConfigureAwait(false);
    }

    public async ValueTask<DomainResult<int>> BroadcastProfileToActiveContactsAsync(
        PublicIdentityId ownerId,
        uint revision,
        CancellationToken ct = default)
    {
        var profileKey = await _identityKeyStore.GetProfileKeyAsync(ownerId, ct).ConfigureAwait(false);
        var pubKey = await _identityKeyStore.GetIdentityPublicKeyAsync(ownerId, ct).ConfigureAwait(false);
        if (profileKey == null || pubKey == null)
        {
            return DomainResult<int>.Failure(new DomainError("PROFILE_KEYS_MISSING", "Identity or profile key is missing for owner."));
        }

        var contacts = await _contactRepository.GetAllForOwnerAsync(ownerId, ct).ConfigureAwait(false);
        var ownerRelays = await ListOwnerRelaysAsync(ownerId, ct).ConfigureAwait(false);
        var sentCount = 0;
        foreach (var contact in contacts)
        {
            if (contact.State != ContactState.Active || contact.TrustLevel == PeerTrustLevel.Blocked)
            {
                continue;
            }

            var channels = await _channelRepository.GetDirectChannelsByPeerAsync(ownerId, contact.RemotePeerId, ct).ConfigureAwait(false);
            foreach (var channel in channels)
            {
                if (channel.Status != DirectChannelStatus.Active || channel.RelayEndpoint == null)
                {
                    continue;
                }

                var sendRes = await ShareProfileWithPeerCoreAsync(
                    ownerId, contact.RemotePeerId, revision, channel.RelayEndpoint, ownerRelays, ct).ConfigureAwait(false);
                if (sendRes.IsSuccess)
                {
                    sentCount++;
                }
                else
                {
                    _logger.LogWarning(
                        "Profile broadcast to peer {PeerId} on channel {ChannelId} failed: {ErrorCode} - {ErrorDescription}",
                        contact.RemotePeerId,
                        channel.Id,
                        sendRes.Error.Code,
                        sendRes.Error.Description);
                }
            }
        }

        using var privKey = await _identityKeyStore.GetIdentityPrivateKeyAsync(ownerId, ct).ConfigureAwait(false);
        var relays = ownerRelays;
        var locator = BlindedProfileLocator.Derive(pubKey, profileKey, _cryptoEngine);
        var groups = await _channelRepository.GetAllGroupsForOwnerAsync(ownerId, ct).ConfigureAwait(false);
        foreach (var group in groups)
        {
            if (group.RelayEndpoint is null || !group.ActiveMembers.Any(m => m.Id == ownerId))
            {
                continue;
            }

            var fetchRes = await _profileDeliveryClient.FetchProfileAsync(group.RelayEndpoint.ToUri(), locator, ct).ConfigureAwait(false);
            if (fetchRes.IsFailure || fetchRes.Value.HostedRevision < revision)
            {
                var relay = group.RelayIdentityId is { } groupRelayId
                    ? relays.FirstOrDefault(r => r.RelayIdentityId == groupRelayId)
                    : relays.FirstOrDefault(r => r.Endpoint == group.RelayEndpoint);
                var profile = await _identityProfileRepo.GetByIdAsync(ownerId, ct).ConfigureAwait(false);
                if (relay is null || profile is null || privKey is null)
                {
                    _logger.LogWarning("Skipped group profile update for {ChannelId}: relay or identity profile missing.", group.Id);
                    continue;
                }

                var writeToken = ProfileWriteToken.Derive(privKey, profileKey, _cryptoEngine);
                var uploadRes = await UploadProfileToRelayAsync(
                    relay,
                    ownerId,
                    locator,
                    writeToken,
                    profileKey,
                    new ProfileMetadata(profile.DisplayName, null, null, revision, null),
                    revision,
                    _timeProvider.UtcNow.AddDays(30),
                    ct).ConfigureAwait(false);
                if (uploadRes.IsFailure)
                {
                    _logger.LogWarning(
                        "Failed to upload profile to relay {RelayEndpoint} before updating group {ChannelId}: {ErrorCode} - {ErrorDescription}",
                        group.RelayEndpoint.Value,
                        group.Id,
                        uploadRes.Error!.Code,
                        uploadRes.Error.Description);
                    continue;
                }
            }

            var groupRes = await _groupLifecycleService.UpdateOwnMemberProfileAsync(
                new UpdateOwnGroupProfileCommand(group.Id, ownerId), ct).ConfigureAwait(false);
            if (groupRes.IsSuccess)
            {
                sentCount++;
            }
            else
            {
                _logger.LogWarning(
                    "Group profile update for {ChannelId} failed: {ErrorCode} - {ErrorDescription}",
                    group.Id,
                    groupRes.Error!.Code,
                    groupRes.Error.Description);
            }
        }

        return DomainResult<int>.Success(sentCount);
    }
}
