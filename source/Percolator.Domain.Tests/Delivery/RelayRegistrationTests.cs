using System.Security.Cryptography;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Tests.TestDoubles;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Tests.Delivery;

[TestFixture]
public sealed class RelayRegistrationTests
{
    private static IdentityKey NewKey() => IdentityKey.FromBytes(RandomNumberGenerator.GetBytes(32));

    [Test]
    public void DeriveRelayIdentityId_SameKey_ProducesSameId()
    {
        var key = NewKey();

        var first = RelayRegistration.DeriveRelayIdentityId(key);
        var second = RelayRegistration.DeriveRelayIdentityId(key);

        first.Should().Be(second);
        first.IsValid.Should().BeTrue();
    }

    [Test]
    public void DeriveRelayIdentityId_DifferentKeys_ProduceDifferentIds()
    {
        var first = RelayRegistration.DeriveRelayIdentityId(NewKey());
        var second = RelayRegistration.DeriveRelayIdentityId(NewKey());

        first.Should().NotBe(second);
    }

    [Test]
    public void DeriveRelayIdentityId_NullKey_Throws()
    {
        var act = () => RelayRegistration.DeriveRelayIdentityId(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public void Create_DerivedId_Succeeds()
    {
        var key = NewKey();
        var derivedId = RelayRegistration.DeriveRelayIdentityId(key);

        var result = RelayRegistration.Create(
            derivedId,
            RelayEndpoint.FromHostAndPort("127.0.0.1", 9000),
            pinnedCertificate: null,
            new FakeDateTimeProvider(),
            key);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Id.Should().Be(derivedId);
        result.Value.RelaySigningPublicKey.Span.ToArray().Should().Equal(key.Span.ToArray());
    }

    [Test]
    public void Create_MismatchedId_FailsWithRelayIdKeyMismatch()
    {
        var key = NewKey();
        var wrongId = PublicIdentityId.New();

        var result = RelayRegistration.Create(
            wrongId,
            RelayEndpoint.FromHostAndPort("127.0.0.1", 9000),
            pinnedCertificate: null,
            new FakeDateTimeProvider(),
            key);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("RELAY_ID_KEY_MISMATCH");
    }

    [Test]
    public void Create_InvalidId_FailsWithInvalidRelayId()
    {
        var key = NewKey();

        var result = RelayRegistration.Create(
            new PublicIdentityId(),
            RelayEndpoint.FromHostAndPort("127.0.0.1", 9000),
            pinnedCertificate: null,
            new FakeDateTimeProvider(),
            key);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("INVALID_RELAY_ID");
    }

    [Test]
    public void Rehydrate_DerivedId_RoundTripsKey()
    {
        var key = NewKey();
        var derivedId = RelayRegistration.DeriveRelayIdentityId(key);

        var registration = RelayRegistration.Rehydrate(
            derivedId,
            RelayEndpoint.FromHostAndPort("127.0.0.1", 9000),
            pinnedCertificate: null,
            DateTimeOffset.UtcNow,
            Array.Empty<RelayMailboxBinding>(),
            key);

        registration.Id.Should().Be(derivedId);
        registration.RelaySigningPublicKey.Span.ToArray().Should().Equal(key.Span.ToArray());
    }

    [Test]
    public void Rehydrate_MismatchedId_Throws()
    {
        var key = NewKey();

        var act = () => RelayRegistration.Rehydrate(
            PublicIdentityId.New(),
            RelayEndpoint.FromHostAndPort("127.0.0.1", 9000),
            pinnedCertificate: null,
            DateTimeOffset.UtcNow,
            Array.Empty<RelayMailboxBinding>(),
            key);

        act.Should().Throw<ArgumentException>();
    }
}
