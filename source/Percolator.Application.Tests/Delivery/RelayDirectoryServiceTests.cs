using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Events;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Sessions;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Delivery;

[TestFixture]
public sealed class RelayDirectoryServiceTests
{
    private sealed class InMemoryIdentityProfileRepository : IIdentityProfileRepository
    {
        private readonly Dictionary<PublicIdentityId, IdentityProfile> _profiles = new();

        public Task<IdentityProfile?> GetByIdAsync(PublicIdentityId id, CancellationToken cancellationToken = default)
        {
            _profiles.TryGetValue(id, out var profile);
            return Task.FromResult(profile);
        }

        public Task<IReadOnlyList<IdentityProfile>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<IdentityProfile>>(_profiles.Values.ToList());

        public Task SaveAsync(IdentityProfile profile, CancellationToken cancellationToken = default)
        {
            _profiles[profile.Id] = profile;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(PublicIdentityId id, CancellationToken cancellationToken = default)
        {
            _profiles.Remove(id);
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryRelayRegistrationRepository : IRelayRegistrationRepository
    {
        private readonly Dictionary<PublicIdentityId, RelayRegistration> _registrations = new();

        public Task<RelayRegistration?> GetByIdAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
        {
            _registrations.TryGetValue(relayIdentityId, out var registration);
            return Task.FromResult(registration);
        }

        public Task<IReadOnlyList<RelayRegistration>> GetAllAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<RelayRegistration>>(_registrations.Values.ToList());

        public Task<IReadOnlyList<RelayRegistration>> GetByOwnerIdentityAsync(PublicIdentityId ownerIdentityId, CancellationToken ct = default)
        {
            var matches = _registrations.Values
                .Where(r => r.Bindings.Any(b => b.OwnerIdentityId == ownerIdentityId))
                .ToList();
            return Task.FromResult<IReadOnlyList<RelayRegistration>>(matches);
        }

        public Task SaveAsync(RelayRegistration registration, CancellationToken ct = default)
        {
            _registrations[registration.Id] = registration;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
        {
            _registrations.Remove(relayIdentityId);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingRelayMailboxProvisioner : IRelayMailboxProvisioner
    {
        public List<(PublicIdentityId OwnerId, PublicIdentityId RelayId, RelayEndpoint Endpoint, MailboxTokenTriad Tokens)> Provisions { get; } = new();
        public List<(PublicIdentityId OwnerId, DeviceId DeviceId, RelayEndpoint Endpoint, MailboxTokenTriad Tokens, uint OpkCount)> Publications { get; } = new();
        public DomainResult? ProvisionResult { get; set; }
        public DomainResult? PublishResult { get; set; }

        public Task<DomainResult> ProvisionMailboxAsync(
            PublicIdentityId ownerIdentityId,
            PublicIdentityId relayIdentityId,
            RelayEndpoint endpoint,
            MailboxTokenTriad tokens,
            CancellationToken ct = default)
        {
            Provisions.Add((ownerIdentityId, relayIdentityId, endpoint, tokens));
            return Task.FromResult(ProvisionResult ?? DomainResult.Success());
        }

        public Task<DomainResult> PublishPreKeyBundleAsync(
            PublicIdentityId ownerIdentityId,
            DeviceId deviceId,
            RelayEndpoint endpoint,
            MailboxTokenTriad tokens,
            uint newOneTimePreKeyCount,
            uint newPqOneTimePreKeyCount,
            CancellationToken ct = default)
        {
            Publications.Add((ownerIdentityId, deviceId, endpoint, tokens, newOneTimePreKeyCount));
            return Task.FromResult(PublishResult ?? DomainResult.Success());
        }

        public Task<DomainResult<RelayPreKeyStatus>> GetPreKeyStatusAsync(
            DeviceId deviceId,
            RelayEndpoint endpoint,
            MailboxTokenTriad tokens,
            CancellationToken ct = default)
            => Task.FromResult(DomainResult<RelayPreKeyStatus>.Success(new RelayPreKeyStatus(false, 0, SignedPreKeyId.None, 0)));
    }

    private InMemoryRelayRegistrationRepository _relayRepository = null!;
    private InMemoryIdentityProfileRepository _profileRepository = null!;
    private InMemoryLocalIdentityKeyStore _identityKeyStore = null!;
    private InMemoryPrivatePreKeyStore _preKeyStore = null!;
    private ApplicationTestCryptoEngine _cryptoEngine = null!;
    private TestDateTimeProvider _timeProvider = null!;
    private RecordingRelayMailboxProvisioner _provisioner = null!;
    private FakeEventPublisher _eventPublisher = null!;
    private RelayDirectoryService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _relayRepository = new InMemoryRelayRegistrationRepository();
        _profileRepository = new InMemoryIdentityProfileRepository();
        _identityKeyStore = new InMemoryLocalIdentityKeyStore();
        _timeProvider = new TestDateTimeProvider();
        _preKeyStore = new InMemoryPrivatePreKeyStore(_timeProvider);
        _cryptoEngine = new ApplicationTestCryptoEngine();
        _provisioner = new RecordingRelayMailboxProvisioner();
        _eventPublisher = new FakeEventPublisher();
        _service = new RelayDirectoryService(
            _relayRepository,
            _profileRepository,
            _identityKeyStore,
            _preKeyStore,
            _cryptoEngine,
            _timeProvider,
            _provisioner,
            _eventPublisher,
            new PrimaryLocalDeviceContext());
    }

    private static RelayEndpoint NewEndpoint(int port) => RelayEndpoint.FromHostAndPort("127.0.0.1", port);

    private PublicIdentityId RegisterIdentityWithKeys()
    {
        var ownerId = PublicIdentityId.New();
        var (priv, pub) = _cryptoEngine.GenerateEphemeralKeyPair();
        _identityKeyStore.RegisterKey(ownerId, priv, IdentityKey.FromSpan(pub.Span), ProfileKey.Generate());
        return ownerId;
    }

    [Test]
    public async Task CreateLocalRelayHostAsync_CreatesProfileKeysAndRegistration()
    {
        var relayId = PublicIdentityId.New();
        var owner1 = PublicIdentityId.New();
        var owner2 = PublicIdentityId.New();

        var result = await _service.CreateLocalRelayHostAsync(
            relayId, "My Relay", NewEndpoint(5100), new[] { owner1, owner2 });

        result.IsSuccess.Should().BeTrue();
        var entry = result.Value!;
        entry.IsLocalRelayHost.Should().BeTrue();
        entry.DisplayName.Should().Be("My Relay");
        entry.LinkedOwnerIdentityIds.Should().BeEquivalentTo(new[] { owner1, owner2 });

        var profile = await _profileRepository.GetByIdAsync(relayId);
        profile.Should().NotBeNull();
        profile!.Role.Should().Be(IdentityRole.RelayHost);
        profile.DisplayName.Should().Be("My Relay");

        (await _identityKeyStore.GetIdentityPublicKeyAsync(relayId)).Should().NotBeNull();
        (await _identityKeyStore.GetProfileKeyAsync(relayId)).Should().NotBeNull();

        var registration = await _relayRepository.GetByIdAsync(relayId);
        registration.Should().NotBeNull();
        registration!.Endpoint.Value.Should().Be("percolator://127.0.0.1:5100");
        registration.Bindings.Select(b => b.OwnerIdentityId).Should().BeEquivalentTo(new[] { owner1, owner2 });
    }

    [Test]
    public async Task CreateLocalRelayHostAsync_PublishesLinkedEventPerInitialOwner()
    {
        var relayId = PublicIdentityId.New();
        var owner1 = PublicIdentityId.New();
        var owner2 = PublicIdentityId.New();

        var result = await _service.CreateLocalRelayHostAsync(
            relayId, "My Relay", NewEndpoint(5100), new[] { owner1, owner2 });

        result.IsSuccess.Should().BeTrue();
        var events = _eventPublisher.PublishedEvents.OfType<MailboxBindingChangedEvent>().ToList();
        events.Should().HaveCount(2);
        events.Should().OnlyContain(e =>
            e.Kind == MailboxBindingChangeKind.Linked && e.RelayIdentityId == relayId);
        events.Select(e => e.OwnerIdentityId).Should().BeEquivalentTo(new[] { owner1, owner2 });
    }

    [Test]
    public async Task LinkIdentityAsync_PublishesLinkedEvent()
    {
        var ownerId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));

        var link = await _service.LinkIdentityAsync(relayId, ownerId, DeviceId.Primary);

        link.IsSuccess.Should().BeTrue();
        _eventPublisher.PublishedEvents.OfType<MailboxBindingChangedEvent>()
            .Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new MailboxBindingChangedEvent(
                ownerId, relayId, MailboxBindingChangeKind.Linked),
                o => o.Excluding(e => e.EventId).Excluding(e => e.OccurredOnUtc));
    }

    [Test]
    public async Task UnlinkIdentityAsync_PublishesUnlinkedEventAfterLinked()
    {
        var ownerId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));
        await _service.LinkIdentityAsync(relayId, ownerId, DeviceId.Primary);

        var unlink = await _service.UnlinkIdentityAsync(relayId, ownerId, DeviceId.Primary);

        unlink.IsSuccess.Should().BeTrue();
        _eventPublisher.PublishedEvents.OfType<MailboxBindingChangedEvent>()
            .Select(e => (e.OwnerIdentityId, e.RelayIdentityId, e.Kind))
            .Should().Equal(
                (ownerId, relayId, MailboxBindingChangeKind.Linked),
                (ownerId, relayId, MailboxBindingChangeKind.Unlinked));
    }

    [Test]
    public async Task LinkIdentityAsync_AlreadyLinked_PublishesNoSecondEvent()
    {
        var ownerId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));
        await _service.LinkIdentityAsync(relayId, ownerId, DeviceId.Primary);

        var relink = await _service.LinkIdentityAsync(relayId, ownerId, DeviceId.Primary);

        relink.IsSuccess.Should().BeTrue("re-link is idempotent");
        _eventPublisher.PublishedEvents.OfType<MailboxBindingChangedEvent>()
            .Should().ContainSingle("the binding did not change on the second link");
    }

    [Test]
    public async Task UnlinkIdentityAsync_OwnerNotLinked_PublishesNoEvent()
    {
        var ownerId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));

        var unlink = await _service.UnlinkIdentityAsync(relayId, ownerId, DeviceId.Primary);

        unlink.IsSuccess.Should().BeTrue("unlink of an absent binding is a no-op success");
        _eventPublisher.PublishedEvents.OfType<MailboxBindingChangedEvent>()
            .Should().BeEmpty("no binding changed, so no event is a fact");
    }

    [Test]
    public async Task ListAsync_DistinguishesLocalRelayHostsFromRemoteRelays()
    {
        var localId = PublicIdentityId.New();
        var remoteId = PublicIdentityId.New();
        var owner = PublicIdentityId.New();

        await _service.CreateLocalRelayHostAsync(localId, "Local Exchange", NewEndpoint(5100), new[] { owner });
        await _service.RegisterRemoteRelayAsync(remoteId, NewEndpoint(5299));

        var entries = await _service.ListAsync();

        var local = entries.Single(e => e.RelayIdentityId == localId);
        local.IsLocalRelayHost.Should().BeTrue();
        local.DisplayName.Should().Be("Local Exchange");
        local.LinkedOwnerIdentityIds.Should().ContainSingle().Which.Should().Be(owner);

        var remote = entries.Single(e => e.RelayIdentityId == remoteId);
        remote.IsLocalRelayHost.Should().BeFalse();
        remote.DisplayName.Should().Be(remote.Endpoint.Value);
    }

    [Test]
    public async Task GetMailboxTokensAsync_ReturnsDerivedDeliveryTokenAndPersistedCsprngTokens()
    {
        var ownerId = RegisterIdentityWithKeys();
        var relayId = PublicIdentityId.New();

        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));
        var link = await _service.LinkIdentityAsync(relayId, ownerId, DeviceId.Primary);
        link.IsSuccess.Should().BeTrue();
        var binding = link.Value!;

        var result = await _service.GetMailboxTokensAsync(ownerId, DeviceId.Primary, relayId);

        result.IsSuccess.Should().BeTrue();
        var triad = result.Value!;
        triad.DrainToken.Span.ToArray().Should().Equal(binding.DrainToken.Span.ToArray());

        var profileKey = (await _identityKeyStore.GetProfileKeyAsync(ownerId))!;
        var expectedDelivery = DeliveryToken.DeriveFromProfileKey(profileKey);
        triad.DeliveryToken.Span.ToArray().Should().Equal(expectedDelivery.Span.ToArray());
    }

    [Test]
    public async Task GetMailboxTokensAsync_NoIdentityKeys_FailsWithIdentityKeysMissing()
    {
        var ownerId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));
        await _service.LinkIdentityAsync(relayId, ownerId, DeviceId.Primary);

        var result = await _service.GetMailboxTokensAsync(ownerId, DeviceId.Primary, relayId);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("IDENTITY_KEYS_MISSING");
    }

    [Test]
    public async Task GetMailboxTokensAsync_OwnerNotLinked_FailsWithBindingNotFound()
    {
        var ownerId = RegisterIdentityWithKeys();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));

        var result = await _service.GetMailboxTokensAsync(ownerId, DeviceId.Primary, relayId);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MAILBOX_BINDING_NOT_FOUND");
    }

    [Test]
    public async Task LinkAndUnlinkIdentityAsync_PersistWithoutInvokingProvisioner()
    {
        var ownerId = PublicIdentityId.New();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));

        var link = await _service.LinkIdentityAsync(relayId, ownerId, DeviceId.Primary);
        link.IsSuccess.Should().BeTrue();
        (await _relayRepository.GetByIdAsync(relayId))!.Bindings.Should().HaveCount(1);

        var unlink = await _service.UnlinkIdentityAsync(relayId, ownerId, DeviceId.Primary);
        unlink.IsSuccess.Should().BeTrue();
        (await _relayRepository.GetByIdAsync(relayId))!.Bindings.Should().BeEmpty();

        _provisioner.Provisions.Should().BeEmpty();
        _provisioner.Publications.Should().BeEmpty();
    }

    [Test]
    public async Task LinkIdentityAsync_UnknownRelay_FailsWithRelayNotFound()
    {
        var result = await _service.LinkIdentityAsync(PublicIdentityId.New(), PublicIdentityId.New(), DeviceId.Primary);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("RELAY_NOT_FOUND");
        _eventPublisher.PublishedEvents.Should().BeEmpty("failed links publish no binding event");
    }

    [Test]
    public async Task ProvisionLinkedMailboxesAsync_ProvisionsAndPublishesPerLinkedRelay()
    {
        var ownerId = RegisterIdentityWithKeys();
        var relay1 = PublicIdentityId.New();
        var relay2 = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relay1, NewEndpoint(5201));
        await _service.RegisterRemoteRelayAsync(relay2, NewEndpoint(5202));
        await _service.LinkIdentityAsync(relay1, ownerId, DeviceId.Primary);
        await _service.LinkIdentityAsync(relay2, ownerId, DeviceId.Primary);

        var result = await _service.ProvisionLinkedMailboxesAsync(ownerId);

        result.IsSuccess.Should().BeTrue();
        _provisioner.Provisions.Select(p => p.RelayId).Should().BeEquivalentTo(new[] { relay1, relay2 });
        _provisioner.Publications.Should().HaveCount(2);
        _provisioner.Publications.Should().OnlyContain(p => p.DeviceId == DeviceId.Primary && p.OpkCount == 100);
        _provisioner.Publications.Select(p => p.Tokens.OwnerIdentityId)
            .Should().BeEquivalentTo(_provisioner.Provisions.Select(p => p.Tokens.OwnerIdentityId));
    }

    [Test]
    public async Task EnsureMailboxProvisionedAsync_UnknownRelay_FailsWithRelayNotFound()
    {
        var result = await _service.EnsureMailboxProvisionedAsync(
            PublicIdentityId.New(), PublicIdentityId.New(), DeviceId.Primary);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("RELAY_NOT_FOUND");
        _provisioner.Provisions.Should().BeEmpty();
    }

    [Test]
    public async Task EnsureMailboxProvisionedAsync_OwnerNotLinked_FailsWithBindingNotFound()
    {
        var ownerId = RegisterIdentityWithKeys();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));

        var result = await _service.EnsureMailboxProvisionedAsync(relayId, ownerId, DeviceId.Primary);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("MAILBOX_BINDING_NOT_FOUND");
        _provisioner.Provisions.Should().BeEmpty();
    }

    [Test]
    public async Task EnsureMailboxProvisionedAsync_ProvisionsThenSkipsWithinFreshnessWindow()
    {
        var ownerId = RegisterIdentityWithKeys();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));
        await _service.LinkIdentityAsync(relayId, ownerId, DeviceId.Primary);

        var first = await _service.EnsureMailboxProvisionedAsync(relayId, ownerId, DeviceId.Primary);
        first.IsSuccess.Should().BeTrue();
        _provisioner.Provisions.Should().ContainSingle().Which.RelayId.Should().Be(relayId);

        var binding = (await _relayRepository.GetByIdAsync(relayId))!.Bindings.Single();
        binding.MailboxProvisionedUtc.Should().Be(_timeProvider.UtcNow);

        var second = await _service.EnsureMailboxProvisionedAsync(relayId, ownerId, DeviceId.Primary);
        second.IsSuccess.Should().BeTrue();
        _provisioner.Provisions.Should().ContainSingle("the mark is inside the 24h freshness window");
    }

    [Test]
    public async Task EnsureMailboxProvisionedAsync_StaleMark_Reprovisions()
    {
        var ownerId = RegisterIdentityWithKeys();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));
        await _service.LinkIdentityAsync(relayId, ownerId, DeviceId.Primary);

        await _service.EnsureMailboxProvisionedAsync(relayId, ownerId, DeviceId.Primary);
        _timeProvider.UtcNow += TimeSpan.FromHours(25);

        var second = await _service.EnsureMailboxProvisionedAsync(relayId, ownerId, DeviceId.Primary);

        second.IsSuccess.Should().BeTrue();
        _provisioner.Provisions.Should().HaveCount(2, "a mark older than 24h rotates");
    }

    [Test]
    public async Task EnsureMailboxProvisionedAsync_ProvisionFailure_LeavesMarkUnset()
    {
        var ownerId = RegisterIdentityWithKeys();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));
        await _service.LinkIdentityAsync(relayId, ownerId, DeviceId.Primary);
        _provisioner.ProvisionResult = DomainResult.Failure(new DomainError("PROVISION", "relay refused"));

        var result = await _service.EnsureMailboxProvisionedAsync(relayId, ownerId, DeviceId.Primary);

        result.IsFailure.Should().BeTrue();
        var binding = (await _relayRepository.GetByIdAsync(relayId))!.Bindings.Single();
        binding.MailboxProvisionedUtc.Should().BeNull("a failed provision must not mark the binding");

        _provisioner.ProvisionResult = null;
        var retry = await _service.EnsureMailboxProvisionedAsync(relayId, ownerId, DeviceId.Primary);
        retry.IsSuccess.Should().BeTrue("retry provisions again after failure");
        _provisioner.Provisions.Should().HaveCount(2);
    }

    [Test]
    public async Task ProvisionLinkedMailboxesAsync_NullProvisioner_ReportsProvisionerUnavailable()
    {
        var ownerId = RegisterIdentityWithKeys();
        var relayId = PublicIdentityId.New();
        await _service.RegisterRemoteRelayAsync(relayId, NewEndpoint(5200));
        await _service.LinkIdentityAsync(relayId, ownerId, DeviceId.Primary);

        var service = new RelayDirectoryService(
            _relayRepository,
            _profileRepository,
            _identityKeyStore,
            _preKeyStore,
            _cryptoEngine,
            _timeProvider,
            new NullRelayMailboxProvisioner(),
            _eventPublisher,
            new PrimaryLocalDeviceContext());

        var result = await service.ProvisionLinkedMailboxesAsync(ownerId);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("PROVISIONER_UNAVAILABLE");
    }
}
