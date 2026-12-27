using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Tests.TestDoubles;
using Percolator.Application.Sessions;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.Features.Profiles;

[TestFixture]
public class ProfileSyncWorkflowTests
{
    private InMemoryPeerContactRepository _contactRepo = null!;
    private InMemoryChannelRepository _channelRepo = null!;
    private FakeRelayDirectory _relayDirectory = null!;
    private InMemoryLocalIdentityKeyStore _keyStore = null!;
    private ChatTestCryptoEngine _cryptoEngine = null!;
    private RecordingChatService _chatService = null!;
    private FakeDateTimeProvider _timeProvider = null!;
    private InMemoryIdentityProfileRepository _identityProfileRepo = null!;
    private FakeProfileDeliveryClient _profileDeliveryClient = null!;
    private InMemoryPeerProfileRepository _peerProfileRepo = null!;
    private RecordingEventPublisher _eventPublisher = null!;
    private ProfileSyncWorkflow _sut = null!;

    private static readonly RelayEndpoint Endpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", 5300);

    [SetUp]
    public void SetUp()
    {
        _contactRepo = new InMemoryPeerContactRepository();
        _channelRepo = new InMemoryChannelRepository();
        _relayDirectory = new FakeRelayDirectory();
        _keyStore = new InMemoryLocalIdentityKeyStore();
        _cryptoEngine = new ChatTestCryptoEngine();
        _chatService = new RecordingChatService();
        _timeProvider = new FakeDateTimeProvider(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));

        _identityProfileRepo = new InMemoryIdentityProfileRepository();
        _profileDeliveryClient = new FakeProfileDeliveryClient();
        _peerProfileRepo = new InMemoryPeerProfileRepository();
        _eventPublisher = new RecordingEventPublisher();

        _sut = new ProfileSyncWorkflow(
            _contactRepo,
            _channelRepo,
            _relayDirectory,
            _keyStore,
            _cryptoEngine,
            _chatService,
            new PrimaryLocalDeviceContext(),
            new FakeGroupLifecycleService(),
            _identityProfileRepo,
            new StubBlobCryptoService(),
            new StubRelayBlobClient(),
            new StubUploadFormClient(),
            new FakeProfileManager(),
            _profileDeliveryClient,
            _peerProfileRepo,
            new FakeBlobStorageService(),
            _eventPublisher,
            _timeProvider,
            NullLogger<ProfileSyncWorkflow>.Instance);
    }

    private async Task<(EphemeralPrivateKey Priv, IdentityKey Pub, ProfileKey Profile)> SeedOwnerKeysAsync(PublicIdentityId ownerId)
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        var profileKey = ProfileKey.Generate();
        await _keyStore.SaveIdentityKeysAsync(ownerId, priv, pub, profileKey);
        return (priv, pub, profileKey);
    }

    private async Task SeedRouteAsync(PublicIdentityId ownerId, PublicIdentityId peerId, PublicIdentityId relayIdentityId)
    {
        var channel = DirectChannel.Create(
            ChannelId.DeterministicForDirect(ownerId, peerId, relayIdentityId), ownerId, peerId, _timeProvider,
            relayEndpoint: Endpoint, relayIdentityId: relayIdentityId).Value!;
        await _channelRepo.SaveDirectAsync(channel);
    }

    private void SeedRelay(PublicIdentityId ownerId, PublicIdentityId relayIdentityId)
    {
        _relayDirectory.SeedLink(Endpoint, ownerId, relayIdentityId);

        _relayDirectory.SeedTokens(ownerId, relayIdentityId, new MailboxTokenTriad(
            ownerId,
            DeviceId.Primary,
            DeliveryToken.DeriveFromProfileKey(ProfileKey.Generate()),
            DrainToken.GenerateRandom(),
            RegistrationId.GenerateRandom()));
    }

    [Test]
    public async Task ShareProfileWithPeerAsync_DispatchesCommand_WithExpectedRevisionProfileKeyLocatorAndSourceEndpoint()
    {
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();
        var relayIdentityId = PublicIdentityId.New();
        var (_, pubKey, profileKey) = await SeedOwnerKeysAsync(ownerId);
        await SeedRouteAsync(ownerId, peerId, relayIdentityId);
        SeedRelay(ownerId, relayIdentityId);
        const uint revision = 7u;

        var result = await _sut.ShareProfileWithPeerAsync(ownerId, peerId, revision);

        result.IsSuccess.Should().BeTrue();
        _chatService.ShareProfileCommands.Should().HaveCount(1);
        var cmd = _chatService.ShareProfileCommands[0];
        cmd.Revision.Should().Be(revision);
        cmd.ProfileKey.Span.SequenceEqual(profileKey.Span).Should().BeTrue();
        var expectedLocator = BlindedProfileLocator.Derive(pubKey, profileKey, _cryptoEngine);
        cmd.BlindedLocator.Span.SequenceEqual(expectedLocator.Span).Should().BeTrue();
        cmd.SourceEndpoint.Should().Be(Endpoint.Value);
    }

    [Test]
    public async Task BroadcastProfileToActiveContactsAsync_SendsOnlyToActiveNonBlockedContacts()
    {
        var ownerId = PublicIdentityId.New();
        var relayIdentityId = PublicIdentityId.New();
        await SeedOwnerKeysAsync(ownerId);
        SeedRelay(ownerId, relayIdentityId);

        var activePeer = PublicIdentityId.New();
        var pendingApprovalPeer = PublicIdentityId.New();
        var rejectedPeer = PublicIdentityId.New();
        var pendingOutboundPeer = PublicIdentityId.New();
        var blockedPeer = PublicIdentityId.New();

        // Every peer gets a direct channel + relay tokens, so an incorrect send attempt
        // would dispatch a command and fail this test.
        foreach (var peer in new[] { activePeer, pendingApprovalPeer, rejectedPeer, pendingOutboundPeer, blockedPeer })
        {
            await SeedRouteAsync(ownerId, peer, relayIdentityId);
        }

        await _contactRepo.SaveAsync(new PeerContact(
            ownerId, activePeer, ContactNickname.Create("Active", activePeer), PeerTrustLevel.Tofu, _timeProvider.UtcNow,
            state: ContactState.Active));
        await _contactRepo.SaveAsync(new PeerContact(
            ownerId, pendingApprovalPeer, ContactNickname.Create("PendingIn", pendingApprovalPeer), PeerTrustLevel.Untrusted, _timeProvider.UtcNow,
            state: ContactState.PendingApproval));
        await _contactRepo.SaveAsync(new PeerContact(
            ownerId, rejectedPeer, ContactNickname.Create("Rejected", rejectedPeer), PeerTrustLevel.Untrusted, _timeProvider.UtcNow,
            state: ContactState.Rejected));
        await _contactRepo.SaveAsync(new PeerContact(
            ownerId, pendingOutboundPeer, ContactNickname.Create("PendingOut", pendingOutboundPeer), PeerTrustLevel.Tofu, _timeProvider.UtcNow,
            state: ContactState.PendingOutbound));
        await _contactRepo.SaveAsync(new PeerContact(
            ownerId, blockedPeer, ContactNickname.Create("Blocked", blockedPeer), PeerTrustLevel.Blocked, _timeProvider.UtcNow,
            state: ContactState.Active));

        var result = await _sut.BroadcastProfileToActiveContactsAsync(ownerId, 3u);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(1);
        _chatService.ShareProfileCommands.Should().HaveCount(1);
        _chatService.ShareProfileCommands[0].RecipientIdentityId.Should().Be(activePeer);
    }

    [Test]
    public async Task BroadcastProfileToActiveContactsAsync_SendsCapabilityOnEverySharedExchange()
    {
        // One contact reachable on two Exchanges: the capability must go out on BOTH
        // active DirectChannels, not an arbitrary single channel.
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();
        var relayAIdentityId = PublicIdentityId.New();
        var relayBIdentityId = PublicIdentityId.New();
        var endpointA = RelayEndpoint.FromHostAndPort("127.0.0.1", 5300);
        var endpointB = RelayEndpoint.FromHostAndPort("127.0.0.1", 5400);
        await SeedOwnerKeysAsync(ownerId);

        foreach (var (endpoint, relayId) in new[] { (endpointA, relayAIdentityId), (endpointB, relayBIdentityId) })
        {
            _relayDirectory.SeedLink(endpoint, ownerId, relayId);
            _relayDirectory.SeedTokens(ownerId, relayId, new MailboxTokenTriad(
                ownerId,
                DeviceId.Primary,
                DeliveryToken.DeriveFromProfileKey(ProfileKey.Generate()),
                DrainToken.GenerateRandom(),
                RegistrationId.GenerateRandom()));
            var channel = DirectChannel.Create(
                ChannelId.DeterministicForDirect(ownerId, peerId, relayId),
                ownerId, peerId, _timeProvider,
                status: DirectChannelStatus.Active,
                relayEndpoint: endpoint,
                relayIdentityId: relayId).Value!;
            await _channelRepo.SaveDirectAsync(channel);
        }

        await _contactRepo.SaveAsync(new PeerContact(
            ownerId, peerId, ContactNickname.Create("Peer", peerId), PeerTrustLevel.Tofu, _timeProvider.UtcNow,
            state: ContactState.Active));

        var result = await _sut.BroadcastProfileToActiveContactsAsync(ownerId, 3u);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(2);
        _chatService.ShareProfileCommands.Should().HaveCount(2);
        _chatService.ShareProfileCommands.Select(c => c.SourceEndpoint)
            .Should().BeEquivalentTo(endpointA.Value, endpointB.Value);
    }

    [Test]
    public async Task ChatInitialPayloadProvider_AdvertisesStoredRevision_AndSelectsChannelRelayIdentity()
    {
        // A persona linked to [RelayA, RelayB] whose channel lives on RelayB must advertise
        // RelayB as SourceEndpoint (RelayIdentityId-first resolution, not FirstOrDefault),
        // and must advertise the real stored ProfileRevision rather than a hardcoded 1.
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();
        var relayAIdentityId = PublicIdentityId.New();
        var relayBIdentityId = PublicIdentityId.New();
        var endpointA = RelayEndpoint.FromHostAndPort("127.0.0.1", 5300);
        var endpointB = RelayEndpoint.FromHostAndPort("127.0.0.1", 5400);
        await SeedOwnerKeysAsync(ownerId);
        _relayDirectory.SeedLink(endpointA, ownerId, relayAIdentityId);
        _relayDirectory.SeedLink(endpointB, ownerId, relayBIdentityId);
        _relayDirectory.SeedTokens(ownerId, relayBIdentityId, new MailboxTokenTriad(
            ownerId,
            DeviceId.Primary,
            DeliveryToken.DeriveFromProfileKey(ProfileKey.Generate()),
            DrainToken.GenerateRandom(),
            RegistrationId.GenerateRandom()));

        var channel = DirectChannel.Create(
            ChannelId.DeterministicForDirect(ownerId, peerId, relayBIdentityId),
            ownerId, peerId, _timeProvider,
            relayEndpoint: endpointB,
            relayIdentityId: relayBIdentityId).Value!;
        await _channelRepo.SaveDirectAsync(channel);

        const uint storedRevision = 7u;
        _identityProfileRepo.Seed(IdentityProfile.Rehydrate(
            ownerId, "Alice", IdentityRole.UserPersona, IdentityState.Active,
            _timeProvider.UtcNow, disabledAtUtc: null, profileRevision: storedRevision));

        var serializer = new TestPayloadSerializer();
        var provider = new ChatInitialPayloadProvider(
            _keyStore,
            _relayDirectory,
            _cryptoEngine,
            serializer,
            _timeProvider,
            _channelRepo,
            new PrimaryLocalDeviceContext(),
            _identityProfileRepo);

        var payload = await provider.CreateInitialPayloadAsync(ownerId, channel.Id);

        payload.Should().NotBeNull();
        var envelope = serializer.Deserialize<ChatPayloadEnvelopeDto>(payload!.Value.Payload).Value!;
        envelope.Type.Should().Be(ChatPayloadType.ProfileCapability);
        var dto = serializer.Deserialize<ProfileCapabilityDto>(envelope.Data).Value!;
        dto.Revision.Should().Be(storedRevision);
        dto.SourceEndpoint.Should().Be(endpointB.Value);
        dto.DeliveryTokenBytes.Should().NotBeNullOrEmpty();
    }
}

internal sealed class StubBlobCryptoService : Percolator.Application.Ports.IBlobCryptoService
{
    public ValueTask<Percolator.Domain.Common.DomainResult<Percolator.Application.Ports.EncryptedBlobPackage>> EncryptAndPackageAsync(
        Stream plaintextStream, string mimeType, CancellationToken ct = default)
        => ValueTask.FromResult(Percolator.Domain.Common.DomainResult<Percolator.Application.Ports.EncryptedBlobPackage>.Failure(
            new Percolator.Domain.Common.DomainError("NOT_IMPLEMENTED", "Stub")));

    public ValueTask<Percolator.Domain.Common.DomainResult<Stream>> DecryptStreamAsync(
        Stream ciphertextStream, byte[] key, byte[] baseNonce, long expectedPlaintextSize, CancellationToken ct = default)
        => ValueTask.FromResult(Percolator.Domain.Common.DomainResult<Stream>.Failure(
            new Percolator.Domain.Common.DomainError("NOT_IMPLEMENTED", "Stub")));
}

internal sealed class StubRelayBlobClient : Percolator.Application.Ports.IRelayBlobClient
{
    public ValueTask<Percolator.Domain.Common.DomainResult<string>> UploadBlobAsync(
        Uri relayEndpoint, Percolator.PluginSdk.BlobId blobId, Stream ciphertextStream,
        Percolator.Domain.Channels.ValueObjects.ChannelId channelId, Percolator.Domain.Delivery.ValueObjects.UploadFormToken uploadFormToken,
        IProgress<Percolator.PluginSdk.TransferProgress>? progress = null, CancellationToken ct = default)
        => ValueTask.FromResult(Percolator.Domain.Common.DomainResult<string>.Success("receipt"));

    public ValueTask<Percolator.Domain.Common.DomainResult<Stream>> DownloadBlobAsync(
        Uri relayEndpoint, Percolator.PluginSdk.BlobId blobId,
        IProgress<Percolator.PluginSdk.TransferProgress>? progress = null, CancellationToken ct = default)
        => ValueTask.FromResult(Percolator.Domain.Common.DomainResult<Stream>.Failure(
            new Percolator.Domain.Common.DomainError("NOT_FOUND", "Stub")));

    public ValueTask<Percolator.Domain.Common.DomainResult> DeleteBlobAsync(
        Uri relayEndpoint, Percolator.PluginSdk.BlobId blobId, CancellationToken ct = default)
        => ValueTask.FromResult(Percolator.Domain.Common.DomainResult.Success());
}

internal sealed class StubUploadFormClient : Percolator.Application.Delivery.Ports.IUploadFormClient
{
    public Task<Percolator.Domain.Common.DomainResult<Percolator.Domain.Delivery.ValueObjects.UploadFormToken>> GetUploadFormAsync(
        Percolator.Domain.Delivery.ValueObjects.RelayEndpoint endpoint,
        Percolator.Domain.Delivery.ValueObjects.RelayDeviceAccountId accountId,
        Percolator.Domain.Delivery.ValueObjects.DrainToken drainToken,
        long contentLength,
        CancellationToken ct = default)
        => Task.FromResult(Percolator.Domain.Common.DomainResult<Percolator.Domain.Delivery.ValueObjects.UploadFormToken>.Failure(
            new Percolator.Domain.Common.DomainError("NOT_IMPLEMENTED", "Stub")));
}
