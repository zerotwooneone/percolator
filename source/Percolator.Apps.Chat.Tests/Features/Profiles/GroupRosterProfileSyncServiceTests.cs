using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Tests.TestDoubles;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.Features.Profiles;

[TestFixture]
public class GroupRosterProfileSyncServiceTests
{
    private InMemoryChannelRepository _channelRepo = null!;
    private FakeRelayDirectory _relayDirectory = null!;
    private InMemoryPeerContactRepository _contactRepo = null!;
    private InMemoryPeerIdentityKeyPinStore _pinStore = null!;
    private InMemoryPeerProfileRepository _profileRepo = null!;
    private FakeProfileDeliveryClient _deliveryClient = null!;
    private FakeProfileManager _profileManager = null!;
    private FakeBlobStorageService _blobStorage = null!;
    private ChatTestCryptoEngine _cryptoEngine = null!;
    private FakeDateTimeProvider _timeProvider = null!;
    private GroupRosterProfileSyncService _sut = null!;

    private PublicIdentityId _localOwnerId;
    private PublicIdentityId _coMemberId;
    private ChannelId _groupId;
    private RelayEndpoint _relayEndpoint;

    [SetUp]
    public void SetUp()
    {
        _channelRepo = new InMemoryChannelRepository();
        _relayDirectory = new FakeRelayDirectory();
        _contactRepo = new InMemoryPeerContactRepository();
        _pinStore = new InMemoryPeerIdentityKeyPinStore();
        _profileRepo = new InMemoryPeerProfileRepository();
        _deliveryClient = new FakeProfileDeliveryClient();
        _profileManager = new FakeProfileManager();
        _blobStorage = new FakeBlobStorageService();
        _cryptoEngine = new ChatTestCryptoEngine();
        _timeProvider = new FakeDateTimeProvider(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));

        _localOwnerId = PublicIdentityId.New();
        _coMemberId = PublicIdentityId.New();
        _groupId = ChannelId.New();
        _relayEndpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", 5130);
        _relayDirectory.SeedLink(_relayEndpoint, _localOwnerId);

        _sut = new GroupRosterProfileSyncService(
            _channelRepo,
            _relayDirectory,
            _contactRepo,
            _pinStore,
            _profileRepo,
            _deliveryClient,
            _profileManager,
            _blobStorage,
            _cryptoEngine,
            _timeProvider,
            new RecordingEventPublisher(),
            NullLogger<GroupRosterProfileSyncService>.Instance);
    }

    [Test]
    public async Task SyncGroupMemberProfilesAsync_ValidSignedCredential_FetchesProfileAndAvatarWithoutCreatingDirectChannel()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        using var profileKey = ProfileKey.Generate();
        var cred = GroupMemberProfileCredential.CreateSigned(
            _groupId, _coMemberId, profileKey.Span, pub, priv.Span, 2, _cryptoEngine);

        var group = GroupChannel.CreateGenesis(_groupId, _localOwnerId, "Core", _timeProvider, _relayEndpoint, new[] { _coMemberId }).Value!;
        group.PromotePendingMember(_coMemberId, cred, _cryptoEngine, _timeProvider);
        await _channelRepo.SaveGroupAsync(group);

        var locator = BlindedProfileLocator.Derive(pub, profileKey, _cryptoEngine);
        var avatarRef = new BlobReference
        {
            Id = BlobId.FromSha256(new byte[32]),
            CiphertextSha256 = new byte[32],
            EncryptionKey = new byte[32],
            BaseNonce = new byte[12],
            PlaintextSizeBytes = 64,
            CiphertextSizeBytes = 80,
            MimeType = "image/png",
            ExpiresAtUtc = _timeProvider.UtcNow.AddDays(7),
            StorageMode = BlobStorageMode.PublicRelayBlob,
            RelayEndpointUri = _relayEndpoint.Value
        };
        _deliveryClient.HostedProfiles[locator] = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _deliveryClient.HostedRevisions[locator] = 2;
        _profileManager.OnDecryptProfile = (_, _, _, rev) =>
            DomainResult<ProfileMetadata>.Success(new ProfileMetadata("Peer2", null, "Bio", rev ?? 2, avatarRef));

        await _sut.SyncGroupMemberProfilesAsync(_groupId, _localOwnerId);

        var saved = await _profileRepo.GetByPeerIdAsync(_localOwnerId, _coMemberId);
        saved.Should().NotBeNull();
        saved!.DisplayName.Should().Be("Peer2");
        saved.Revision.Should().Be(2);
        (await _channelRepo.GetDirectByPeerAsync(_localOwnerId, _coMemberId)).Should().BeNull();
    }

    [Test]
    public async Task SyncGroupMemberProfilesAsync_TamperedSignature_RejectsBeforeFetch()
    {
        var (_, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        using var profileKey = ProfileKey.Generate();
        var forgedCred = new GroupMemberProfileCredential(profileKey.Span, pub, 1, new byte[64]);

        var group = GroupChannel.Rehydrate(
            _groupId,
            "Core",
            new EpochNumber(1),
            _timeProvider.UtcNow,
            _timeProvider.UtcNow,
            new[]
            {
                new ChannelMember(_localOwnerId, ChannelRole.Admin, new MembershipState.Active(EpochNumber.Genesis, _timeProvider.UtcNow)),
                new ChannelMember(_coMemberId, ChannelRole.Member, new MembershipState.Active(new EpochNumber(1), _timeProvider.UtcNow), forgedCred)
            },
            payloads: null,
            _relayEndpoint);
        await _channelRepo.SaveGroupAsync(group);

        var sutWithStrictVerify = new GroupRosterProfileSyncService(
            _channelRepo,
            _relayDirectory,
            _contactRepo,
            _pinStore,
            _profileRepo,
            _deliveryClient,
            _profileManager,
            _blobStorage,
            new RejectingVerifyCryptoEngine(_cryptoEngine),
            _timeProvider,
            new RecordingEventPublisher(),
            NullLogger<GroupRosterProfileSyncService>.Instance);

        await sutWithStrictVerify.SyncGroupMemberProfilesAsync(_groupId, _localOwnerId);

        _deliveryClient.FetchCallCount.Should().Be(0);
        (await _profileRepo.GetByPeerIdAsync(_localOwnerId, _coMemberId)).Should().BeNull();
    }

    private sealed class RejectingVerifyCryptoEngine(Percolator.Domain.Security.Ports.ICryptoEngine inner) : Percolator.Domain.Security.Ports.ICryptoEngine
    {
        public (Percolator.Domain.Security.ValueObjects.ChainKey NextChainKey, Percolator.Domain.Security.ValueObjects.MessageKey DerivedMessageKey) StepRatchet(Percolator.Domain.Security.ValueObjects.ChainKey currentChainKey) => inner.StepRatchet(currentChainKey);
        public (Percolator.Domain.Security.ValueObjects.ChainKey NextRootKey, Percolator.Domain.Security.ValueObjects.ChainKey DerivedChainKey) KdfRk(Percolator.Domain.Security.ValueObjects.ChainKey currentRootKey, Percolator.Domain.Security.ValueObjects.SharedSecret dhSecret) => inner.KdfRk(currentRootKey, dhSecret);
        public Percolator.Domain.Security.ValueObjects.SharedSecret ComputeDiffieHellman(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> publicKey) => inner.ComputeDiffieHellman(privateKey, publicKey);
        public (Percolator.Domain.Security.ValueObjects.EphemeralPrivateKey PrivateKey, Percolator.Domain.Identities.ValueObjects.DhPublicKey PublicKey) GenerateEphemeralKeyPair() => inner.GenerateEphemeralKeyPair();
        public Percolator.Domain.Security.ValueObjects.SharedSecret DerivePqxdhMasterSecret(ReadOnlySpan<byte> dh1, ReadOnlySpan<byte> dh2, ReadOnlySpan<byte> dh3, ReadOnlySpan<byte> dh4OrEmpty, ReadOnlySpan<byte> pqSharedSecret) => inner.DerivePqxdhMasterSecret(dh1, dh2, dh3, dh4OrEmpty, pqSharedSecret);
        public (Percolator.Domain.Security.ValueObjects.PqPreKeyPrivateBytes PrivateKey, Percolator.Domain.Security.ValueObjects.PqPreKeyPublicBytes PublicKey) GeneratePqPreKeyPair() => inner.GeneratePqPreKeyPair();
        public (Percolator.Domain.Security.ValueObjects.PqKemCiphertextBytes Ciphertext, Percolator.Domain.Security.ValueObjects.PqSharedSecretBytes SharedSecret) PqKemEncapsulate(Percolator.Domain.Security.ValueObjects.PqPreKeyPublicBytes publicKey) => inner.PqKemEncapsulate(publicKey);
        public Percolator.Domain.Security.ValueObjects.PqSharedSecretBytes PqKemDecapsulate(Percolator.Domain.Security.ValueObjects.PqPreKeyPrivateBytes privateKey, Percolator.Domain.Security.ValueObjects.PqKemCiphertextBytes ciphertext) => inner.PqKemDecapsulate(privateKey, ciphertext);
        public byte[] EncryptAesGcm(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData) => inner.EncryptAesGcm(key, nonce, plaintext, associatedData);
        public byte[] DecryptAesGcm(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> associatedData) => inner.DecryptAesGcm(key, nonce, ciphertext, associatedData);
        public bool VerifyEd25519Signature(IdentityKey publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature) => false;
        public byte[] SignEd25519(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message) => inner.SignEd25519(privateKey, message);
        public byte[] HkdfSha256(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> info, int outputLength) => inner.HkdfSha256(ikm, salt, info, outputLength);
    }

    [Test]
    public async Task SyncGroupMemberProfilesAsync_PinnedIdentityKeyMismatch_RejectsBeforeFetch()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        var (_, otherPubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        await _pinStore.VerifyOrPinAsync(_localOwnerId, _coMemberId, IdentityKey.FromSpan(otherPubRaw.Span), _timeProvider.UtcNow);

        using var profileKey = ProfileKey.Generate();
        var cred = GroupMemberProfileCredential.CreateSigned(
            _groupId, _coMemberId, profileKey.Span, pub, priv.Span, 1, _cryptoEngine);

        var group = GroupChannel.CreateGenesis(_groupId, _localOwnerId, "Core", _timeProvider, _relayEndpoint, new[] { _coMemberId }).Value!;
        group.PromotePendingMember(_coMemberId, cred, _cryptoEngine, _timeProvider);
        await _channelRepo.SaveGroupAsync(group);

        await _sut.SyncGroupMemberProfilesAsync(_groupId, _localOwnerId);

        _deliveryClient.FetchCallCount.Should().Be(0);
        (await _profileRepo.GetByPeerIdAsync(_localOwnerId, _coMemberId)).Should().BeNull();
    }

    [Test]
    public async Task SyncGroupMemberProfilesAsync_HostedRevisionRollback_RejectsSave()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        using var profileKey = ProfileKey.Generate();
        var cred = GroupMemberProfileCredential.CreateSigned(
            _groupId, _coMemberId, profileKey.Span, pub, priv.Span, 5, _cryptoEngine);

        var group = GroupChannel.CreateGenesis(_groupId, _localOwnerId, "Core", _timeProvider, _relayEndpoint, new[] { _coMemberId }).Value!;
        group.PromotePendingMember(_coMemberId, cred, _cryptoEngine, _timeProvider);
        await _channelRepo.SaveGroupAsync(group);

        var locator = BlindedProfileLocator.Derive(pub, profileKey, _cryptoEngine);
        _deliveryClient.HostedProfiles[locator] = new ProfileCiphertextPackage(new byte[12], new byte[1040]);
        _deliveryClient.HostedRevisions[locator] = 3; // < 5 rollback

        await _sut.SyncGroupMemberProfilesAsync(_groupId, _localOwnerId);

        _deliveryClient.FetchCallCount.Should().Be(1);
        (await _profileRepo.GetByPeerIdAsync(_localOwnerId, _coMemberId)).Should().BeNull();
    }

    [Test]
    public async Task SyncGroupMemberProfilesAsync_TofuPinsAreIsolatedPerPersona_AndFailedFetchHonorsCooldown()
    {
        var (priv, pubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var pub = IdentityKey.FromSpan(pubRaw.Span);
        var (_, otherPubRaw) = _cryptoEngine.GenerateEphemeralKeyPair();
        var otherOwnerId = PublicIdentityId.New();

        // Pin a different key under otherOwnerId; _localOwnerId must remain unaffected.
        await _pinStore.VerifyOrPinAsync(otherOwnerId, _coMemberId, IdentityKey.FromSpan(otherPubRaw.Span), _timeProvider.UtcNow);

        using var profileKey = ProfileKey.Generate();
        var cred = GroupMemberProfileCredential.CreateSigned(
            _groupId, _coMemberId, profileKey.Span, pub, priv.Span, 1, _cryptoEngine);
        var group = GroupChannel.CreateGenesis(_groupId, _localOwnerId, "Core", _timeProvider, _relayEndpoint, new[] { _coMemberId }).Value!;
        group.PromotePendingMember(_coMemberId, cred, _cryptoEngine, _timeProvider);
        await _channelRepo.SaveGroupAsync(group);

        // First sync fails fetch (nothing hosted) -> records 30s cooldown
        await _sut.SyncGroupMemberProfilesAsync(_groupId, _localOwnerId);
        _deliveryClient.FetchCallCount.Should().Be(1);

        // Immediate second sync within 30s must be suppressed by cooldown
        await _sut.SyncGroupMemberProfilesAsync(_groupId, _localOwnerId);
        _deliveryClient.FetchCallCount.Should().Be(1);
    }

    private sealed class InMemoryPeerIdentityKeyPinStore : Percolator.Application.Ports.IPeerIdentityKeyPinStore
    {
        private readonly Dictionary<(PublicIdentityId Owner, PublicIdentityId Peer), IdentityKey> _pins = new();

        public Task<IdentityKey?> GetPinnedKeyAsync(
            PublicIdentityId localOwnerId,
            PublicIdentityId peerId,
            CancellationToken ct = default)
        {
            return Task.FromResult(_pins.TryGetValue((localOwnerId, peerId), out var existing) ? existing : null);
        }

        public Task<Percolator.Application.Ports.PeerIdentityKeyPinRecord?> GetPinRecordAsync(
            PublicIdentityId localOwnerId,
            PublicIdentityId peerId,
            CancellationToken ct = default)
            => Task.FromResult<Percolator.Application.Ports.PeerIdentityKeyPinRecord?>(null);

        public Task<Percolator.Domain.Common.DomainResult> AcknowledgeKeyChangeAsync(
            PublicIdentityId localOwnerId,
            PublicIdentityId peerId,
            IdentityKey expectedKey,
            DateTimeOffset timestampUtc,
            CancellationToken ct = default)
            => Task.FromResult(Percolator.Domain.Common.DomainResult.Success());

        public Task<Percolator.Domain.Common.DomainResult> SetVerificationStatusAsync(
            PublicIdentityId localOwnerId,
            PublicIdentityId peerId,
            IdentityKey expectedKey,
            Percolator.Application.Ports.IdentityVerificationStatus status,
            DateTimeOffset timestampUtc,
            CancellationToken ct = default)
            => Task.FromResult(Percolator.Domain.Common.DomainResult.Success());

        public Task<Percolator.Application.Ports.IdentityPinOutcome> VerifyOrPinAsync(
            PublicIdentityId localOwnerId,
            PublicIdentityId peerId,
            IdentityKey observedKey,
            DateTimeOffset observedAtUtc,
            Percolator.Application.Ports.IdentityTrustDirection direction = Percolator.Application.Ports.IdentityTrustDirection.Sending,
            CancellationToken ct = default)
        {
            if (!_pins.TryGetValue((localOwnerId, peerId), out var existing))
            {
                _pins[(localOwnerId, peerId)] = observedKey;
                return Task.FromResult(Percolator.Application.Ports.IdentityPinOutcome.PinnedFirstUse);
            }

            return Task.FromResult(existing.Equals(observedKey)
                ? Percolator.Application.Ports.IdentityPinOutcome.MatchedExisting
                : Percolator.Application.Ports.IdentityPinOutcome.KeyMismatch);
        }
    }
}
