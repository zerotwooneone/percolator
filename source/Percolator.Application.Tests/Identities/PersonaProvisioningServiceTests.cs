using Percolator.Application.Identities;
using Percolator.Application.Tests.TestDoubles;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.Identities;

[TestFixture]
public sealed class PersonaProvisioningServiceTests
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

    private InMemoryIdentityProfileRepository _profileRepo = null!;
    private InMemoryLocalIdentityKeyStore _keyStore = null!;
    private InMemoryPrivatePreKeyStore _preKeyStore = null!;
    private ApplicationTestCryptoEngine _cryptoEngine = null!;
    private PersonaProvisioningService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _profileRepo = new InMemoryIdentityProfileRepository();
        _keyStore = new InMemoryLocalIdentityKeyStore();
        _preKeyStore = new InMemoryPrivatePreKeyStore(new TestDateTimeProvider());
        _cryptoEngine = new ApplicationTestCryptoEngine();
        _service = new PersonaProvisioningService(
            _profileRepo,
            _keyStore,
            _preKeyStore,
            _cryptoEngine,
            new TestDateTimeProvider());
    }

    [Test]
    public async Task ProvisionUserPersona_PersistsProfileIdentityKeyAndBothSignedPreKeys()
    {
        var identityId = PublicIdentityId.New();

        var result = await _service.ProvisionUserPersonaAsync(
            identityId, "  Calm Fox  ", DeviceId.Primary);

        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error!.ToString() : null);
        var provisioned = result.Value!;
        provisioned.IdentityId.Should().Be(identityId);
        provisioned.DisplayName.Should().Be("Calm Fox", "the display name is trimmed on provisioning");
        provisioned.InitialSignedPreKeyId.Should().Be(SignedPreKeyId.First);
        provisioned.InitialPqSignedPreKeyId.Should().Be(PqPreKeyId.First);

        var profile = await _profileRepo.GetByIdAsync(identityId);
        profile.Should().NotBeNull();
        profile!.DisplayName.Should().Be("Calm Fox");
        profile.Role.Should().Be(IdentityRole.UserPersona);

        var storedIdentityKey = await _keyStore.GetIdentityPublicKeyAsync(identityId);
        storedIdentityKey.Should().NotBeNull("the identity key pair must be persisted");
        storedIdentityKey!.ToArray().Should().BeEquivalentTo(provisioned.IdentityPublicKey.ToArray());

        var spk = await _preKeyStore.GetSignedPreKeyAsync(identityId, DeviceId.Primary);
        spk.Should().NotBeNull("provisioning must seed a classical signed pre-key — handshakes fail without it");

        var pqSpk = await _preKeyStore.GetPqSignedPreKeyAsync(identityId, DeviceId.Primary);
        pqSpk.Should().NotBeNull("provisioning must seed the PQ signed pre-key — PQXDH handshakes fail without it");
    }
}
