using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Application.Groups;
using Percolator.Application.Ports;
using Percolator.Application.Services;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk.Events;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Groups;

[TestFixture]
public sealed class GroupStateSynchronizerSelfRemovalTests
{
    private readonly ChannelId _channelId = ChannelId.New();
    private readonly PublicIdentityId _ownerId = PublicIdentityId.New();
    private readonly PublicIdentityId _relayIdentityId = PublicIdentityId.New();
    private readonly RelayEndpoint _endpoint = RelayEndpoint.Parse("percolator://relay.test:5001");

    private FakeDateTimeProvider _timeProvider = null!;
    private InMemoryChannelRepository _channelRepo = null!;
    private InMemoryGroupCredentialsRepository _credentialsRepo = null!;
    private FakeRelayDirectory _relayDirectory = null!;
    private InMemoryAuthCredentialStore _authCredentialStore = null!;
    private StubRelayAuthCredentialClient _authCredentialClient = null!;
    private StubZkProofEngine _proofEngine = null!;
    private QueueableGroupRelayClient _relayClient = null!;
    private FakeEventPublisher _eventPublisher = null!;
    private GroupStateSynchronizer _sut = null!;

    [SetUp]
    public void SetUp()
    {
        _timeProvider = new FakeDateTimeProvider { UtcNow = new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero) };
        _channelRepo = new InMemoryChannelRepository();
        _credentialsRepo = new InMemoryGroupCredentialsRepository();
        _relayDirectory = new FakeRelayDirectory();
        _relayDirectory.AddEntry(new RelayDirectoryEntry(
            _relayIdentityId, "relay", _endpoint, false, new[] { _ownerId }));
        _authCredentialStore = new InMemoryAuthCredentialStore();
        _authCredentialClient = new StubRelayAuthCredentialClient();
        _proofEngine = new StubZkProofEngine();
        _relayClient = new QueueableGroupRelayClient();
        _eventPublisher = new FakeEventPublisher();

        _sut = new GroupStateSynchronizer(
            _channelRepo,
            _credentialsRepo,
            _relayClient,
            new NotReachedWireCodec(),
            _relayDirectory,
            _authCredentialStore,
            _authCredentialClient,
            _proofEngine,
            new NotReachedZkGroupCrypto(),
            new ApplicationTestCryptoEngine(),
            new GroupSendEndorsementCoordinator(
                new NotReachedEndorsementStore(),
                _proofEngine,
                _credentialsRepo,
                _channelRepo,
                _timeProvider),
            _timeProvider,
            _eventPublisher,
            new NoOpChannelLockService(),
            new RepositoryPersistenceUnit(_channelRepo, _credentialsRepo),
            new InMemoryPeerIdentityKeyPinStore(),
            NullLogger<GroupStateSynchronizer>.Instance);
    }

    private GroupChannel SaveOwnedGroup()
    {
        var group = GroupChannel.CreateGenesis(
            _channelId, _ownerId, "Test Group", _timeProvider,
            relayEndpoint: _endpoint).Value!;
        _channelRepo.SaveGroupAsync(group).GetAwaiter().GetResult();
        _credentialsRepo.SaveAsync(new GroupCredentials(
            _channelId,
            GroupMasterKey.FromSpan(new byte[32]),
            ZkGroupPublicParams.FromSpan(new byte[32]),
            BlobKey.FromSpan(new byte[32]))).GetAwaiter().GetResult();
        return group;
    }

    [Test]
    public async Task Reconcile_SelfNotOnRoster_ReturnsSuccessWithoutFetching()
    {
        SaveOwnedGroup();
        var outsider = PublicIdentityId.New();

        var result = await _sut.ReconcileFromRelayAsync(_channelId, outsider);

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        _relayClient.FetchCalls.Should().Be(0, "a persona already off the roster must not hit the relay");
        _eventPublisher.PublishedEvents.Should().BeEmpty();
    }

    [Test]
    public async Task Reconcile_DeniedFetchWithFreshCredential_ConvergesAsSelfRemoval()
    {
        var group = SaveOwnedGroup();
        var epochBefore = group.CurrentEpoch;

        var result = await _sut.ReconcileFromRelayAsync(_channelId, _ownerId);

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        // First fetch is denied on the cached credential; the second uses a
        // freshly-issued credential before the denial is trusted.
        _relayClient.FetchCalls.Should().Be(2);
        _authCredentialClient.IssueCalls.Should().BeGreaterThanOrEqualTo(1);

        var reloaded = await _channelRepo.GetGroupByIdAsync(_channelId);
        reloaded!.Members.Should().NotContain(m => m.Id == _ownerId,
            "a roster-authoritative denial must converge the local aggregate");
        reloaded.CurrentEpoch.Value.Should().BeGreaterThan(epochBefore.Value);
        _eventPublisher.PublishedEvents.OfType<GroupMemberRemovedApplicationEvent>()
            .Should().ContainSingle(e => e.MemberId == _ownerId);
    }

    [Test]
    public async Task Reconcile_RefreshFailure_DoesNotSelfEvict()
    {
        var group = SaveOwnedGroup();
        // Seed a cached credential so the initial acquire hits the cache and the
        // first fetch is attempted; the fetch denial then triggers a credential
        // refresh, which fails transiently — an unverified denial must NOT evict.
        var redemptionTime = (ulong)(_timeProvider.UtcNow.ToUnixTimeSeconds() / 86400) * 86400;
        await _authCredentialStore.SaveAsync(
            _relayIdentityId,
            _ownerId,
            new CachedAuthCredential(
                ServerPublicParamsBytes.FromSpan(new byte[32]),
                AuthCredentialBytes.FromSpan(new byte[32]),
                redemptionTime));
        _authCredentialClient.FailIssues = true;

        var result = await _sut.ReconcileFromRelayAsync(_channelId, _ownerId);

        result.IsFailure.Should().BeTrue("an unverifiable denial must surface as an error, not a self-eviction");
        _relayClient.FetchCalls.Should().Be(1, "the fetch must run once before refresh is attempted");
        _authCredentialClient.IssueCalls.Should().Be(1, "only the refresh should issue — the cached credential served the first acquire");
        var reloaded = await _channelRepo.GetGroupByIdAsync(_channelId);
        reloaded!.Members.Should().Contain(m => m.Id == _ownerId);
        _eventPublisher.PublishedEvents.Should().BeEmpty();
    }

    [Test]
    public async Task Reconcile_RefreshSucceedsThenStaleSnapshot_ReconcilesWithoutRemoval()
    {
        var group = SaveOwnedGroup();
        // Fetch #1 denied (stale cached credential), fetch #2 succeeds with a
        // stale-revision snapshot after the fresh credential — no self-removal.
        _relayClient.EnqueueFetchResult(DomainResult<GroupStateRelaySnapshot>.Failure(
            new DomainError(DomainErrorCodes.InvalidZkProof, "stale credential rejected")));
        _relayClient.EnqueueFetchResult(DomainResult<GroupStateRelaySnapshot>.Success(
            new GroupStateRelaySnapshot(
                group.CurrentEpoch,
                ZkGroupPublicParams.FromSpan(new byte[32]),
                EncryptedFieldBytes.FromSpan(new byte[16]),
                EncryptedFieldBytes.FromSpan(new byte[16]),
                Array.Empty<RelayMemberEntry>(),
                Array.Empty<RelayPendingMemberEntry>(),
                GroupSendEndorsements: null)));

        var result = await _sut.ReconcileFromRelayAsync(_channelId, _ownerId);

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        _relayClient.FetchCalls.Should().Be(2);
        var reloaded = await _channelRepo.GetGroupByIdAsync(_channelId);
        reloaded!.Members.Should().Contain(m => m.Id == _ownerId,
            "a fetch that succeeds after credential refresh must not trigger self-removal");
        _eventPublisher.PublishedEvents.Should().BeEmpty();
    }

    [Test]
    public async Task Reconcile_DeniedFetch_LeavesNonMemberRosterUntouched()
    {
        var memberId = PublicIdentityId.New();
        var group = SaveOwnedGroup();
        group.InviteMember(_ownerId, memberId, ChannelRole.Member, _timeProvider).IsSuccess.Should().BeTrue();
        group.PromotePendingMember(memberId, _timeProvider).IsSuccess.Should().BeTrue();
        await _channelRepo.SaveGroupAsync(group);

        var result = await _sut.ReconcileFromRelayAsync(_channelId, _ownerId);

        result.IsSuccess.Should().BeTrue(result.Error.Description);
        var reloaded = await _channelRepo.GetGroupByIdAsync(_channelId);
        reloaded!.Members.Select(m => m.Id).Should().BeEquivalentTo(new[] { memberId },
            "only the denied persona is removed — other members are untouched");
    }

    private sealed class QueueableGroupRelayClient : IAnonymousGroupRelayClient
    {
        private readonly Queue<DomainResult<GroupStateRelaySnapshot>> _fetchResults = new();

        public int FetchCalls { get; private set; }

        public void EnqueueFetchResult(DomainResult<GroupStateRelaySnapshot> result) => _fetchResults.Enqueue(result);

        public Task<DomainResult<CreateGroupRelayResult>> CreateGroupAsync(CreateGroupRelayRequest request, CancellationToken ct)
            => throw new NotSupportedException();

        public Task<DomainResult<GroupChangeRelayResult>> ApplyGroupChangeAsync(ApplyGroupChangeRelayRequest request, CancellationToken ct)
            => throw new NotSupportedException();

        public Task<DomainResult<GroupStateRelaySnapshot>> FetchGroupStateAsync(
            ChannelId channelId, RelayEndpoint relayEndpoint, ZkPresentationBytes authPresentation, CancellationToken ct)
        {
            FetchCalls++;
            var result = _fetchResults.Count > 0
                ? _fetchResults.Dequeue()
                : DomainResult<GroupStateRelaySnapshot>.Failure(
                    new DomainError(DomainErrorCodes.InvalidZkProof, "membership presentation rejected"));
            return Task.FromResult(result);
        }
    }

    private sealed class InMemoryAuthCredentialStore : IAuthCredentialStore
    {
        private readonly Dictionary<(PublicIdentityId, PublicIdentityId, ulong), CachedAuthCredential> _store = new();

        public Task<CachedAuthCredential?> GetAsync(
            PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, ulong redemptionTimeEpochSeconds, CancellationToken ct = default)
            => Task.FromResult(_store.TryGetValue((relayIdentityId, ownerIdentityId, redemptionTimeEpochSeconds), out var c) ? c : (CachedAuthCredential?)null);

        public Task SaveAsync(PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, CachedAuthCredential credential, CancellationToken ct = default)
        {
            _store[(relayIdentityId, ownerIdentityId, credential.RedemptionTimeEpochSeconds)] = credential;
            return Task.CompletedTask;
        }
    }

    private sealed class StubRelayAuthCredentialClient : IRelayAuthCredentialClient
    {
        public int IssueCalls { get; private set; }
        public bool FailIssues { get; set; }

        public Task<DomainResult<AuthCredentialIssuanceResult>> IssueAuthCredentialAsync(
            RelayEndpoint endpoint, PublicIdentityId ownerIdentityId, ulong redemptionTimeEpochSeconds, CancellationToken ct = default)
        {
            IssueCalls++;
            if (FailIssues)
            {
                return Task.FromResult(DomainResult<AuthCredentialIssuanceResult>.Failure(
                    new DomainError("RELAY_UNAVAILABLE", "credential issuance failed")));
            }
            return Task.FromResult(DomainResult<AuthCredentialIssuanceResult>.Success(new AuthCredentialIssuanceResult(
                ServerPublicParamsBytes.FromSpan(new byte[32]),
                AuthCredentialResponseBytes.FromSpan(new byte[64]))));
        }
    }

    private sealed class StubZkProofEngine : IZkProofEngine
    {
        public DomainResult<AuthCredentialBytes> ReceiveAuthCredential(
            AuthCredentialResponseBytes response, PublicIdentityId ownerId, ulong redemptionTimeEpochSeconds, ServerPublicParamsBytes serverPublicParams)
            => DomainResult<AuthCredentialBytes>.Success(AuthCredentialBytes.FromSpan(new byte[32]));

        public ZkPresentationBytes PresentAuthCredential(
            AuthCredentialBytes credential, ServerPublicParamsBytes serverPublicParams, GroupMasterKey masterKey)
            => ZkPresentationBytes.FromSpan(new byte[16]);

        public DomainResult<UuidCiphertextBytes> EncryptUuid(PublicIdentityId identityId, GroupMasterKey masterKey) => throw new NotSupportedException();
        public DomainResult<PublicIdentityId> DecryptUuid(UuidCiphertextBytes ciphertext, GroupMasterKey masterKey) => throw new NotSupportedException();
        public DomainResult<IReadOnlyList<GroupSendEndorsementBytes>> ReceiveGroupSendEndorsements(
            GroupSendEndorsementsResponseBytes response, IReadOnlyList<PublicIdentityId> activeMemberIds, DateTimeOffset nowUtc, GroupMasterKey masterKey, ServerPublicParamsBytes serverPublicParams) => throw new NotSupportedException();
        public DomainResult<GroupSendEndorsementBytes> CombineGroupSendEndorsements(IReadOnlyList<GroupSendEndorsementBytes> endorsements) => throw new NotSupportedException();
        public DomainResult<GroupSendEndorsementBytes> RemoveGroupSendEndorsement(GroupSendEndorsementBytes combined, GroupSendEndorsementBytes toRemove) => throw new NotSupportedException();
        public DomainResult<GroupSendFullTokenBytes> CreateGroupSendFullToken(GroupSendEndorsementBytes endorsement, GroupMasterKey groupMasterKey, ulong expirationEpochSeconds) => throw new NotSupportedException();
        public DomainResult<ulong> GetGroupSendEndorsementsExpiration(GroupSendEndorsementsResponseBytes response) => throw new NotSupportedException();
    }

    private sealed class NotReachedZkGroupCrypto : IZkGroupCryptoOperations
    {
        public ZkGroupKeyMaterial GenerateGroupMaterial() => throw new NotSupportedException();
        public ZkGroupPublicParams DerivePublicParams(GroupMasterKey masterKey) => throw new NotSupportedException();
        public BlobKey DeriveBlobKey(GroupMasterKey masterKey) => throw new NotSupportedException();
        public UuidCiphertextBytes EncryptAci(GroupMasterKey masterKey, PublicIdentityId aci) => throw new NotSupportedException();
        public DomainResult<PublicIdentityId> DecryptAci(GroupMasterKey masterKey, UuidCiphertextBytes ciphertext) => throw new NotSupportedException();
    }

    private sealed class NotReachedEndorsementStore : IGroupSendEndorsementStore
    {
        public bool TryGet(ChannelId channelId, PublicIdentityId localOwnerId, out GroupSendEndorsementCacheEntry? entry) { entry = null; return false; }
        public void Set(ChannelId channelId, PublicIdentityId localOwnerId, GroupSendEndorsementCacheEntry entry) { }
        public void Remove(ChannelId channelId, PublicIdentityId localOwnerId) { }
    }

    private sealed class NotReachedWireCodec : IGroupWireCodec
    {
        public EncryptedFieldBytes EncryptTitle(string title, BlobKey blobKey, ChannelId channelId) => throw new NotSupportedException();
        public DomainResult<string> DecryptTitle(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId) => throw new NotSupportedException();
        public EncryptedFieldBytes EncryptAvatar(EncryptedGroupAvatar avatar, BlobKey blobKey, ChannelId channelId) => throw new NotSupportedException();
        public DomainResult<EncryptedGroupAvatar> DecryptAvatar(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId) => throw new NotSupportedException();
        public EncryptedFieldBytes EncryptDescription(string description, BlobKey blobKey, ChannelId channelId) => throw new NotSupportedException();
        public DomainResult<string> DecryptDescription(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId) => throw new NotSupportedException();
        public EncryptedFieldBytes EncryptDisappearingTimer(uint? timerSeconds, BlobKey blobKey, ChannelId channelId) => throw new NotSupportedException();
        public DomainResult<uint?> DecryptDisappearingTimer(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId) => throw new NotSupportedException();
        public EncryptedFieldBytes EncryptMemberProfile(GroupMemberProfileCredential credential, BlobKey blobKey, ChannelId channelId, UuidCiphertextBytes memberCiphertext) => throw new NotSupportedException();
        public DomainResult<GroupMemberProfileCredential> DecryptMemberProfile(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId, UuidCiphertextBytes memberCiphertext) => throw new NotSupportedException();
        public GroupChangeActionsBytes SerializeChangeActions(RelayAppliedMutation applied) => throw new NotSupportedException();
        public DomainResult<GroupChangeActionsDocument> DeserializeChangeActions(GroupChangeActionsBytes actions) => throw new NotSupportedException();
        public DomainResult<GroupChangeActionsDocument> DeserializeSignedChangeActions(SignedGroupChangeBytes signedChange) => throw new NotSupportedException();
        public DomainResult<GroupChangeActionsDocument> VerifyAndDeserializeSignedChangeActions(SignedGroupChangeBytes signedChange, ChannelId channelId, IdentityKey relaySigningPublicKey, ICryptoEngine cryptoEngine) => throw new NotSupportedException();
    }

    private sealed class RepositoryPersistenceUnit(
        InMemoryChannelRepository channelRepo,
        InMemoryGroupCredentialsRepository credentialsRepo) : IGroupStatePersistenceUnit
    {
        public async Task SaveGroupAndCredentialsAsync(GroupChannel group, GroupCredentials credentials, CancellationToken ct = default)
        {
            await channelRepo.SaveGroupAsync(group, ct);
            await credentialsRepo.SaveAsync(credentials, ct);
        }
    }
}
