using System.Security.Cryptography;
using Percolator.Application.Ports;
using Percolator.Application.Services;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Services;

[TestFixture]
public sealed class BlobStorageServiceTests
{
    private FakeChannelRepository _channelRepo = null!;
    private FakeChannelRelayResolver _relayResolver = null!;
    private FakeBlobCryptoService _cryptoService = null!;
    private FakeRelayBlobClient _relayBlobClient = null!;
    private FakeUploadFormClient _uploadFormClient = null!;
    private InMemoryRelayRegistrationRepository _relayRegistrationRepository = null!;
    private FakeLocalDeviceContext _localDeviceContext = null!;
    private FakeLocalChunkStore _localChunkStore = null!;
    private TestDateTimeProvider _timeProvider = null!;

    private BlobStorageService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _channelRepo = new FakeChannelRepository();
        _relayResolver = new FakeChannelRelayResolver();
        _cryptoService = new FakeBlobCryptoService();
        _relayBlobClient = new FakeRelayBlobClient();
        _uploadFormClient = new FakeUploadFormClient();
        _relayRegistrationRepository = new InMemoryRelayRegistrationRepository();
        _localDeviceContext = new FakeLocalDeviceContext();
        _localChunkStore = new FakeLocalChunkStore();
        _timeProvider = new TestDateTimeProvider();

        _service = new BlobStorageService(
            _channelRepo,
            _relayResolver,
            _cryptoService,
            _relayBlobClient,
            _uploadFormClient,
            _relayRegistrationRepository,
            _localDeviceContext,
            _localChunkStore,
            _timeProvider);
    }

    [Test]
    public async Task UploadBlobAsync_DirectChannel_WithoutRelay_ReturnsNoRelayEndpointError()
    {
        // Arrange
        var channelId = ChannelId.New();
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();

        var directChannel = DirectChannel.Create(channelId, ownerId, peerId, _timeProvider).Value!;
        await _channelRepo.SaveDirectAsync(directChannel);

        var request = new BlobUploadRequest(
            new MemoryStream([1, 2, 3]),
            "image/jpeg",
            3,
            channelId);

        // Act
        var result = await _service.UploadBlobAsync(request);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("CHANNEL_RELAY_UNAVAILABLE");
    }

    [Test]
    public async Task UploadBlobAsync_RelayedChannel_UploadsToRelayAndStagesLocally()
    {
        // Arrange
        var channelId = ChannelId.New();
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();

        var directChannel = DirectChannel.Create(channelId, ownerId, peerId, _timeProvider).Value!;
        await _channelRepo.SaveDirectAsync(directChannel);

        var relayUri = new Uri("percolator://relay.example.com");
        _relayResolver.SetRelay(channelId, RelayEndpoint.FromUri(relayUri));
        var tenancyBinding = await SeedRelayRegistrationAsync(relayUri, ownerId);

        var request = new BlobUploadRequest(
            new MemoryStream([1, 2, 3]),
            "image/png",
            3,
            channelId);

        // Act
        var result = await _service.UploadBlobAsync(request);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var uploadResult = result.Value!;
        uploadResult.StorageMode.Should().Be(BlobStorageMode.ChannelRelay);
        uploadResult.Reference.RelayEndpointUri.Should().Be(relayUri.ToString());
        (await _localChunkStore.HasBlobAsync(uploadResult.Reference.Id)).Should().BeTrue();
        _relayBlobClient.UploadedBlobs.ContainsKey(uploadResult.Reference.Id).Should().BeTrue();
        _uploadFormClient.CallCount.Should().Be(1);
        _uploadFormClient.LastAccountId.OwnerIdentityId.Should().Be(ownerId);
        _uploadFormClient.LastAccountId.DeviceId.Should().Be(_localDeviceContext.LocalDeviceId);
        _uploadFormClient.LastMaxBytes.Should().Be(3);
        _uploadFormClient.LastDrainToken.Should().BeSameAs(tenancyBinding.DrainToken);
        _relayBlobClient.LastUploadFormToken.Should().BeSameAs(_uploadFormClient.TokenToReturn);
    }

    [Test]
    public async Task UploadBlobAsync_GroupChannel_UploadsOnceToCommonRelay()
    {
        // Arrange
        var channelId = ChannelId.New();
        var creatorId = PublicIdentityId.New();

        var groupChannel = GroupChannel.CreateGenesis(channelId, creatorId, "General", _timeProvider).Value!;
        await _channelRepo.SaveGroupAsync(groupChannel);

        var groupRelayUri = new Uri("percolator://grouprelay.example.com");
        _relayResolver.SetRelay(channelId, RelayEndpoint.FromUri(groupRelayUri));
        await SeedRelayRegistrationAsync(groupRelayUri, creatorId);

        var request = new BlobUploadRequest(
            new MemoryStream([1, 2, 3, 4]),
            "video/mp4",
            4,
            channelId);

        // Act
        var result = await _service.UploadBlobAsync(request);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var uploadResult = result.Value!;
        uploadResult.StorageMode.Should().Be(BlobStorageMode.ChannelRelay);
        uploadResult.Reference.RelayEndpointUri.Should().Be(groupRelayUri.ToString());
        (await _localChunkStore.HasBlobAsync(uploadResult.Reference.Id)).Should().BeTrue();
        _relayBlobClient.UploadedBlobs.ContainsKey(uploadResult.Reference.Id).Should().BeTrue();
        _uploadFormClient.CallCount.Should().Be(1);
        _uploadFormClient.LastAccountId.OwnerIdentityId.Should().Be(creatorId);
        _uploadFormClient.LastMaxBytes.Should().Be(4);
    }

    [Test]
    public async Task UploadBlobAsync_RelativeUploadResultUri_StoresAbsoluteReferenceUri()
    {
        // The real relay answers UploadBlindBlob with a path-relative URI ("/blobs/{id}");
        // the stored reference must canonicalize it against the anchor so download-side
        // trusted-endpoint validation (UriKind.Absolute) does not reject it.
        var channelId = ChannelId.New();
        var creatorId = PublicIdentityId.New();

        var groupChannel = GroupChannel.CreateGenesis(channelId, creatorId, "General", _timeProvider).Value!;
        await _channelRepo.SaveGroupAsync(groupChannel);

        var groupRelayUri = new Uri("percolator://grouprelay.example.com");
        _relayResolver.SetRelay(channelId, RelayEndpoint.FromUri(groupRelayUri));
        await SeedRelayRegistrationAsync(groupRelayUri, creatorId);

        _relayBlobClient.NextUploadResultUri = "/blobs/deadbeef";

        var request = new BlobUploadRequest(
            new MemoryStream([1, 2, 3]),
            "image/png",
            3,
            channelId);

        var result = await _service.UploadBlobAsync(request);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Reference.RelayEndpointUri.Should().Be("percolator://grouprelay.example.com/blobs/deadbeef");
    }

    [Test]
    public async Task UploadBlobAsync_WhenUploadFormRequestFails_DoesNotUpload()
    {
        // Arrange
        var channelId = ChannelId.New();
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();
        var directChannel = DirectChannel.Create(channelId, ownerId, peerId, _timeProvider).Value!;
        await _channelRepo.SaveDirectAsync(directChannel);

        var relayUri = new Uri("percolator://relay.example.com");
        _relayResolver.SetRelay(channelId, RelayEndpoint.FromUri(relayUri));
        await SeedRelayRegistrationAsync(relayUri, ownerId);
        _uploadFormClient.ResultOverride = DomainResult<UploadFormToken>.Failure(
            new DomainError("UPLOAD_FORM_UNAVAILABLE", "Relay rejected the upload form request."));

        var request = new BlobUploadRequest(
            new MemoryStream([1, 2, 3]),
            "image/png",
            3,
            channelId);

        // Act
        var result = await _service.UploadBlobAsync(request);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("UPLOAD_FORM_UNAVAILABLE");
        _uploadFormClient.CallCount.Should().Be(1);
        _relayBlobClient.UploadedBlobs.Should().BeEmpty();
    }

    [Test]
    public async Task UploadBlobAsync_RelayedChannelWithoutMailboxBinding_DoesNotUpload()
    {
        // Arrange
        var channelId = ChannelId.New();
        var ownerId = PublicIdentityId.New();
        var peerId = PublicIdentityId.New();
        var directChannel = DirectChannel.Create(channelId, ownerId, peerId, _timeProvider).Value!;
        await _channelRepo.SaveDirectAsync(directChannel);

        var relayUri = new Uri("percolator://relay.example.com");
        _relayResolver.SetRelay(channelId, RelayEndpoint.FromUri(relayUri));

        var request = new BlobUploadRequest(
            new MemoryStream([1, 2, 3]),
            "image/png",
            3,
            channelId);

        // Act
        var result = await _service.UploadBlobAsync(request);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("UPLOAD_TENANCY_UNAVAILABLE");
        _uploadFormClient.CallCount.Should().Be(0);
        _relayBlobClient.UploadedBlobs.Should().BeEmpty();
    }

    [Test]
    public async Task UploadGenesisBlobAsync_UnpersistedChannel_UploadsUnderInitiatorBinding()
    {
        // Arrange — the channel is intentionally NOT saved: genesis uploads run
        // before channel persistence, so the initiator's binding is the tenancy authority.
        var channelId = ChannelId.New();
        var creatorId = PublicIdentityId.New();

        var groupRelayUri = new Uri("percolator://grouprelay.example.com");
        var endpoint = RelayEndpoint.FromUri(groupRelayUri);
        var tenancyBinding = await SeedRelayRegistrationAsync(groupRelayUri, creatorId);

        var request = new BlobUploadRequest(
            new MemoryStream([1, 2, 3]),
            "image/png",
            3,
            channelId);

        // Act
        var result = await _service.UploadGenesisBlobAsync(request, creatorId, endpoint);

        // Assert
        result.IsSuccess.Should().BeTrue();
        var uploadResult = result.Value!;
        uploadResult.Reference.RelayEndpointUri.Should().Be(groupRelayUri.ToString());
        (await _localChunkStore.HasBlobAsync(uploadResult.Reference.Id)).Should().BeTrue();
        _relayBlobClient.UploadedBlobs.Should().ContainKey(uploadResult.Reference.Id);
        _uploadFormClient.CallCount.Should().Be(1);
        _uploadFormClient.LastAccountId.OwnerIdentityId.Should().Be(creatorId);
        _uploadFormClient.LastAccountId.DeviceId.Should().Be(_localDeviceContext.LocalDeviceId);
        _uploadFormClient.LastDrainToken.Should().BeSameAs(tenancyBinding.DrainToken);
    }

    [Test]
    public async Task UploadGenesisBlobAsync_InitiatorWithoutBinding_DoesNotUpload()
    {
        // Arrange — a registration exists on the relay, but bound to a different owner:
        // the initiator cannot borrow another owner's tenancy for a genesis upload.
        var channelId = ChannelId.New();
        var creatorId = PublicIdentityId.New();
        var otherOwnerId = PublicIdentityId.New();

        var groupRelayUri = new Uri("percolator://grouprelay.example.com");
        var endpoint = RelayEndpoint.FromUri(groupRelayUri);
        await SeedRelayRegistrationAsync(groupRelayUri, otherOwnerId);

        var request = new BlobUploadRequest(
            new MemoryStream([1, 2, 3]),
            "image/png",
            3,
            channelId);

        // Act
        var result = await _service.UploadGenesisBlobAsync(request, creatorId, endpoint);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("UPLOAD_TENANCY_UNAVAILABLE");
        _uploadFormClient.CallCount.Should().Be(0);
        _relayBlobClient.UploadedBlobs.Should().BeEmpty();
    }

    [Test]
    public async Task UploadGenesisBlobAsync_UnregisteredRelay_DoesNotUpload()
    {
        // Arrange — no local mailbox registration exists for the target relay at all.
        var channelId = ChannelId.New();
        var creatorId = PublicIdentityId.New();
        var endpoint = RelayEndpoint.FromUri(new Uri("percolator://unregistered.example.com"));

        var request = new BlobUploadRequest(
            new MemoryStream([1, 2, 3]),
            "image/png",
            3,
            channelId);

        // Act
        var result = await _service.UploadGenesisBlobAsync(request, creatorId, endpoint);

        // Assert
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("UPLOAD_TENANCY_UNAVAILABLE");
        _relayBlobClient.UploadedBlobs.Should().BeEmpty();
    }

    [Test]
    public async Task DownloadBlobAsync_WhenLocallyCached_ReturnsWithoutNetworkCall()
    {
        // Arrange
        var blobId = new BlobId("test-cached-blob");
        await _localChunkStore.SaveBlobAsync(blobId, new MemoryStream([10, 20, 30]));

        var blobRef = new BlobReference
        {
            Id = blobId,
            CiphertextSha256 = new byte[32],
            EncryptionKey = new byte[32],
            BaseNonce = new byte[12],
            PlaintextSizeBytes = 3,
            CiphertextSizeBytes = 3,
            MimeType = "image/jpeg",
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(7),
            StorageMode = BlobStorageMode.ChannelRelay,
            RelayEndpointUri = "percolator://relay.example.com"
        };

        var request = new BlobDownloadRequest(blobRef);

        // Act
        var result = await _service.DownloadBlobAsync(request);

        // Assert
        result.IsSuccess.Should().BeTrue();
        result.Value!.ContentLength.Should().Be(3);
        result.Value!.MimeType.Should().Be("image/jpeg");
        _relayBlobClient.DownloadCallCount.Should().Be(0);
    }

    private async Task<RelayMailboxBinding> SeedRelayRegistrationAsync(Uri relayUri, PublicIdentityId ownerId)
    {
        var endpoint = RelayEndpoint.FromUri(relayUri);
        var relayKey = IdentityKey.FromBytes(RandomNumberGenerator.GetBytes(32));
        var registration = RelayRegistration.Create(
            RelayRegistration.DeriveRelayIdentityId(relayKey),
            endpoint,
            pinnedCertificate: null,
            _timeProvider,
            relayKey).Value!;
        var linkResult = registration.LinkIdentity(ownerId, _localDeviceContext.LocalDeviceId, _timeProvider);
        linkResult.IsSuccess.Should().BeTrue();
        await _relayRegistrationRepository.SaveAsync(registration);
        return linkResult.Value!;
    }

    private sealed class FakeChannelRepository : IChannelRepository
    {
        private readonly Dictionary<ChannelId, DirectChannel> _directs = [];
        private readonly Dictionary<ChannelId, GroupChannel> _groups = [];

        public Task<DirectChannel?> GetDirectByIdAsync(ChannelId id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_directs.GetValueOrDefault(id));

        public Task<DirectChannel?> GetDirectByPeerAsync(PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_directs.Values.FirstOrDefault(d => d.OwnerIdentityId == ownerId && d.RemotePeerId == remotePeerId));

        public Task<IReadOnlyList<DirectChannel>> GetDirectChannelsByPeerAsync(PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DirectChannel>>(_directs.Values.Where(d => d.OwnerIdentityId == ownerId && d.RemotePeerId == remotePeerId).ToList());

        public Task<GroupChannel?> GetGroupByIdAsync(ChannelId id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_groups.GetValueOrDefault(id));

        public Task<IReadOnlyList<GroupChannel>> GetAllGroupsForOwnerAsync(PublicIdentityId ownerId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GroupChannel>>(_groups.Values.ToList());

        public Task SaveDirectAsync(DirectChannel channel, CancellationToken cancellationToken = default)
        {
            _directs[channel.Id] = channel;
            return Task.CompletedTask;
        }

        public Task SaveGroupAsync(GroupChannel channel, CancellationToken cancellationToken = default)
        {
            _groups[channel.Id] = channel;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeChannelRelayResolver : IChannelRelayResolver
    {
        private readonly Dictionary<ChannelId, RelayEndpoint> _relays = [];

        public void SetRelay(ChannelId channelId, RelayEndpoint relayEndpoint) => _relays[channelId] = relayEndpoint;

        public void RegisterRelayForChannel(ChannelId channelId, RelayEndpoint relayEndpoint) => SetRelay(channelId, relayEndpoint);

        public ValueTask<RelayEndpoint?> ResolveRelayForChannelAsync(ChannelId channelId, CancellationToken ct = default) =>
            ValueTask.FromResult(_relays.GetValueOrDefault(channelId));
    }

    private sealed class FakeBlobCryptoService : IBlobCryptoService
    {
        public ValueTask<DomainResult<EncryptedBlobPackage>> EncryptAndPackageAsync(
            Stream plaintextStream,
            string mimeType,
            CancellationToken ct = default)
        {
            var memory = new MemoryStream();
            plaintextStream.CopyTo(memory);
            var bytes = memory.ToArray();

            var sha = new byte[32];
            Array.Fill(sha, (byte)0xAA);

            var key = new byte[32];
            var nonce = new byte[12];

            return ValueTask.FromResult(DomainResult<EncryptedBlobPackage>.Success(
                new EncryptedBlobPackage(
                    new MemoryStream(bytes),
                    sha,
                    key,
                    nonce,
                    bytes.Length,
                    bytes.Length)));
        }

        public ValueTask<DomainResult<Stream>> DecryptStreamAsync(
            Stream ciphertextStream,
            byte[] encryptionKey,
            byte[] baseNonce,
            long unpaddedPlaintextSize,
            CancellationToken ct = default)
        {
            var ms = new MemoryStream();
            ciphertextStream.CopyTo(ms);
            ms.Position = 0;
            return ValueTask.FromResult(DomainResult<Stream>.Success(ms));
        }
    }

    private sealed class FakeRelayBlobClient : IRelayBlobClient
    {
        public readonly Dictionary<BlobId, byte[]> UploadedBlobs = [];
        public int DownloadCallCount { get; private set; }
        public UploadFormToken? LastUploadFormToken { get; private set; }
        public string? NextUploadResultUri { get; set; }

        public ValueTask<DomainResult<string>> UploadBlobAsync(
            Uri relayUri,
            BlobId blobId,
            Stream ciphertextStream,
            ChannelId channelId,
            UploadFormToken uploadFormToken,
            IProgress<TransferProgress>? progress = null,
            CancellationToken ct = default)
        {
            LastUploadFormToken = uploadFormToken;
            using var ms = new MemoryStream();
            ciphertextStream.CopyTo(ms);
            UploadedBlobs[blobId] = ms.ToArray();
            return ValueTask.FromResult(DomainResult<string>.Success(NextUploadResultUri ?? relayUri.ToString()));
        }

        public ValueTask<DomainResult<Stream>> DownloadBlobAsync(
            Uri relayUri,
            BlobId blobId,
            IProgress<TransferProgress>? progress = null,
            CancellationToken ct = default)
        {
            DownloadCallCount++;
            if (UploadedBlobs.TryGetValue(blobId, out var bytes))
            {
                return ValueTask.FromResult(DomainResult<Stream>.Success(new MemoryStream(bytes)));
            }

            return ValueTask.FromResult(DomainResult<Stream>.Failure(new DomainError("NOT_FOUND", "Blob not found")));
        }

        public ValueTask<DomainResult> DeleteBlobAsync(Uri relayUri, BlobId blobId, CancellationToken ct = default)
        {
            UploadedBlobs.Remove(blobId);
            return ValueTask.FromResult(DomainResult.Success());
        }
    }

    private sealed class FakeLocalChunkStore : ILocalChunkStore
    {
        private readonly Dictionary<BlobId, byte[]> _store = [];

        public ValueTask<bool> HasBlobAsync(BlobId blobId, CancellationToken ct = default) =>
            ValueTask.FromResult(_store.ContainsKey(blobId));

        public ValueTask<Stream> OpenReadAsync(BlobId blobId, CancellationToken ct = default) =>
            ValueTask.FromResult<Stream>(new MemoryStream(_store[blobId]));

        public ValueTask SaveBlobAsync(BlobId blobId, Stream contentStream, CancellationToken ct = default)
        {
            using var ms = new MemoryStream();
            contentStream.CopyTo(ms);
            _store[blobId] = ms.ToArray();
            return ValueTask.CompletedTask;
        }

        public ValueTask DeleteBlobAsync(BlobId blobId, CancellationToken ct = default)
        {
            _store.Remove(blobId);
            return ValueTask.CompletedTask;
        }
    }
}
