using Microsoft.Extensions.Logging;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Application.Ports;
using Percolator.Domain.Security.Ports;
using Percolator.PluginSdk;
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
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask<DomainResult> ShareProfileWithPeerAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        uint revision,
        CancellationToken ct = default)
    {
        var profileKey = await _identityKeyStore.GetProfileKeyAsync(ownerId, ct).ConfigureAwait(false);
        var pubKey = await _identityKeyStore.GetIdentityPublicKeyAsync(ownerId, ct).ConfigureAwait(false);
        if (profileKey == null || pubKey == null)
        {
            return DomainResult.Failure(new DomainError("PROFILE_KEYS_MISSING", "Identity or profile key is missing for owner."));
        }

        var directChannel = await _channelRepository.GetDirectByPeerAsync(ownerId, peerId, ct).ConfigureAwait(false);
        if (directChannel == null)
        {
            return DomainResult.Failure(new DomainError("DIRECT_CHANNEL_NOT_FOUND", "No direct channel exists for peer."));
        }

        if (directChannel.RelayEndpoint == null)
        {
            return DomainResult.Failure(new DomainError("RELAY_ENDPOINT_MISSING", "Direct channel has no relay endpoint."));
        }

        var relays = await _relayDirectory.ListAsync(ct).ConfigureAwait(false);
        var relay = relays.FirstOrDefault(r => r.Endpoint == directChannel.RelayEndpoint);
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
            default(DeviceId),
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
        var sentCount = 0;
        foreach (var contact in contacts)
        {
            if (contact.State != ContactState.Active || contact.TrustLevel == PeerTrustLevel.Blocked)
            {
                continue;
            }

            var sendRes = await ShareProfileWithPeerAsync(ownerId, contact.RemotePeerId, revision, ct).ConfigureAwait(false);
            if (sendRes.IsSuccess)
            {
                sentCount++;
            }
            else
            {
                _logger.LogWarning(
                    "Profile broadcast to peer {PeerId} failed: {ErrorCode} - {ErrorDescription}",
                    contact.RemotePeerId,
                    sendRes.Error.Code,
                    sendRes.Error.Description);
            }
        }

        var groups = await _channelRepository.GetAllGroupsForOwnerAsync(ownerId, ct).ConfigureAwait(false);
        foreach (var group in groups)
        {
            if (group.RelayEndpoint is null || !group.ActiveMembers.Any(m => m.Id == ownerId))
            {
                continue;
            }

            var groupRes = await _groupLifecycleService.UpdateOwnMemberProfileAsync(
                new UpdateOwnGroupProfileCommand(group.Id, ownerId), ct).ConfigureAwait(false);
            if (groupRes.IsSuccess)
            {
                sentCount++;
            }
        }

        return DomainResult<int>.Success(sentCount);
    }
}
