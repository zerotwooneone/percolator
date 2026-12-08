namespace Percolator.Infrastructure.Tests.Persistence.Relay;

using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Tests.Persistence.TestSupport;

[TestFixture]
public class SqliteRelayPreKeyRepositoryTests
{
    private SqliteTestDb _testDb = null!;
    private SqliteRelayPreKeyRepository _repository = null!;

    [SetUp]
    public void SetUp()
    {
        _testDb = new SqliteTestDb();
        _repository = new SqliteRelayPreKeyRepository(_testDb.ContextFactory);
    }

    [TearDown]
    public void TearDown()
    {
        _testDb.Dispose();
    }

    [Test]
    public async Task SaveAndConsumeBundle_DequeuesOneTimePreKeyAtomically()
    {
        // Arrange
        var routingToken = BlindedRoutingToken.New();
        var deviceId = DeviceId.Primary;
        var identityKey = IdentityKey.FromSpan(new byte[32]);
        var signedPreKey = DhPublicKey.FromSpan(new byte[32]);
        var signature = DeviceLinkProof.FromSpan(new byte[64]);

        var opk1 = (1u, DhPublicKey.FromSpan(new byte[32]));
        var opk2 = (2u, DhPublicKey.FromSpan(new byte[32]));

        var pqLastResort = new HostedPqOneTimePreKey(
            new PqPreKeyId(100u),
            PqPreKeyPublicBytes.FromSpan(new byte[1569]),
            DeviceLinkProof.FromSpan(new byte[64]));

        var bundle = RelayHostedPreKeyBundle.Rehydrate(
            routingToken,
            deviceId,
            identityKey,
            signedPreKey,
            signature,
            SignedPreKeyId.First,
            pqLastResort,
            new[] { opk1, opk2 });

        // Act - Save bundle
        await _repository.SaveAsync(bundle);

        var loaded = await _repository.GetAsync(routingToken, deviceId);
        loaded.Should().NotBeNull();
        loaded!.AvailableOneTimePreKeyCount.Should().Be(2);

        // Consume one OPK
        var consumed = loaded.ConsumeBundle();
        consumed.IsSuccess.Should().BeTrue();
        consumed.Value.OneTimePreKeyId.Should().Be(1u);
        loaded.AvailableOneTimePreKeyCount.Should().Be(1);

        // Re-save updated bundle
        await _repository.SaveAsync(loaded);

        // Assert - Reload in fresh context
        var newRepo = new SqliteRelayPreKeyRepository(_testDb.ContextFactory);
        var reloaded = await newRepo.GetAsync(routingToken, deviceId);

        reloaded.Should().NotBeNull();
        reloaded!.AvailableOneTimePreKeyCount.Should().Be(1);

        // Consume second OPK
        var secondConsumed = reloaded.ConsumeBundle();
        secondConsumed.IsSuccess.Should().BeTrue();
        secondConsumed.Value.OneTimePreKeyId.Should().Be(2u);
        reloaded.AvailableOneTimePreKeyCount.Should().Be(0);
    }
}
