namespace Percolator.Application.Tests.Invitations;

using System;
using System.Security.Cryptography;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Application.Invitations;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

[TestFixture]
public sealed class PeerInvitationCodecTests
{
    private PeerInvitationCodec _codec = null!;

    [SetUp]
    public void SetUp()
    {
        _codec = new PeerInvitationCodec();
    }

    [Test]
    public void Encode_NullPayload_ThrowsArgumentNullException()
    {
        Action act = () => _codec.Encode(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Test]
    public void Encode_ProducesUrlWithPercolatorInvitePrefix()
    {
        var id = PublicIdentityId.New();
        var key = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));
        var endpoint = RelayEndpoint.Create("percolator://relay.example.com").Value;
        var signingKey = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));

        var payload = new PeerInvitationPayload(id, key, endpoint, signingKey);
        var url = _codec.Encode(payload);

        url.Should().StartWith("percolator://invite/");
    }

    [Test]
    public void Decode_RoundtripUrl_PreservesAllFields()
    {
        var id = PublicIdentityId.New();
        var key = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));
        var endpoint = RelayEndpoint.Create("percolator://relay.example.com:5100").Value;
        var signingKey = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));

        var original = new PeerInvitationPayload(id, key, endpoint, signingKey);
        var encoded = _codec.Encode(original);

        var result = _codec.Decode(encoded);
        result.IsSuccess.Should().BeTrue();
        result.Value.IdentityId.Should().Be(id);
        result.Value.IdentityKey.Should().Be(key);
        result.Value.RelayEndpoint.Should().Be(endpoint);
        result.Value.RelaySigningPublicKey.Should().Be(signingKey);
        result.Value.RelayIdentityId.Should().Be(
            Percolator.Domain.Delivery.Model.RelayRegistration.DeriveRelayIdentityId(signingKey));
    }

    [Test]
    public void Decode_WithoutSchemePrefix_PreservesAllFields()
    {
        var id = PublicIdentityId.New();
        var key = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));
        var endpoint = RelayEndpoint.Create("percolator://relay.example.com:5100").Value;
        var signingKey = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));

        var original = new PeerInvitationPayload(id, key, endpoint, signingKey);
        var encoded = _codec.Encode(original);
        var withoutScheme = encoded["percolator://".Length..];

        var result = _codec.Decode(withoutScheme);
        result.IsSuccess.Should().BeTrue();
        result.Value.IdentityId.Should().Be(id);
        result.Value.IdentityKey.Should().Be(key);
        result.Value.RelayEndpoint.Should().Be(endpoint);
    }

    [Test]
    public void Decode_WithoutPercolatorPrefix_ReturnsFailure()
    {
        var id = PublicIdentityId.New();
        var key = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));
        var endpoint = RelayEndpoint.Create("percolator://relay.local").Value;
        var signingKey = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));

        var payload = new PeerInvitationPayload(id, key, endpoint, signingKey);
        var url = _codec.Encode(payload);
        var stripped = url.Replace("percolator://invite/", "");

        var result = _codec.Decode(stripped);
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_INVITATION_URI");
    }

    [Test]
    public void Decode_EmptyOrWhitespace_ReturnsFailure()
    {
        _codec.Decode("").IsFailure.Should().BeTrue();
        _codec.Decode("   ").IsFailure.Should().BeTrue();
        _codec.Decode(null!).IsFailure.Should().BeTrue();
    }

    [Test]
    public void Decode_GarbageString_ReturnsFailure()
    {
        var result = _codec.Decode("RandomGarbageStringThatIsNotAUrlOrValidBinaryPayload!");
        result.IsFailure.Should().BeTrue();
    }

    [Test]
    public void Decode_UnsupportedVersion_ReturnsFailure()
    {
        var raw = new byte[83]; // version-3 minimum payload length
        raw[0] = 0x01; // version 1 (obsolete, unsupported)

        var base64Url = System.Buffers.Text.Base64Url.EncodeToString(raw);
        var result = _codec.Decode($"percolator://invite/{base64Url}");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNSUPPORTED_VERSION");
    }

    [Test]
    public void Decode_Version2Payload_ReturnsFailure()
    {
        var raw = new byte[83];
        raw[0] = 0x02; // version 2 (no relay signing key — unsupported)

        var base64Url = System.Buffers.Text.Base64Url.EncodeToString(raw);
        var result = _codec.Decode($"percolator://invite/{base64Url}");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("UNSUPPORTED_VERSION");
    }

    [Test]
    public void Decode_AllZeroRelaySigningKey_ReturnsFailure()
    {
        var id = PublicIdentityId.New();
        var key = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));
        var signingKey = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));
        var endpoint = RelayEndpoint.Create("percolator://relay.example.com").Value;

        var encoded = _codec.Encode(new PeerInvitationPayload(id, key, endpoint, signingKey));
        var base64Url = encoded["percolator://invite/".Length..];
        var raw = System.Buffers.Text.Base64Url.DecodeFromChars(base64Url);
        Array.Clear(raw, 49, 32); // zero the relay signing key field

        var result = _codec.Decode($"percolator://invite/{System.Buffers.Text.Base64Url.EncodeToString(raw)}");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_RELAY_SIGNING_KEY");
    }

    [Test]
    public void Decode_TruncatedBinaryPayload_ReturnsFailure()
    {
        var raw = new byte[30]; // less than 51 bytes minimum
        raw[0] = 0x02;

        var base64Url = System.Buffers.Text.Base64Url.EncodeToString(raw);
        var result = _codec.Decode($"percolator://invite/{base64Url}");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("INVALID_INVITATION_PAYLOAD");
    }

    [Test]
    public void ToDomain_And_FromDomain_RoundtripsSuccessfully()
    {
        var id = PublicIdentityId.New();
        var key = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));
        var endpoint = RelayEndpoint.Create("percolator://relay.domain.com").Value;
        var signingKey = IdentityKey.FromSpan(RandomNumberGenerator.GetBytes(32));

        var original = new PeerInvitationPayload(id, key, endpoint, signingKey);
        var domainInvitation = original.ToDomain().Value;

        domainInvitation.InviterIdentityId.Should().Be(id);
        domainInvitation.InviterIdentityKey.Should().Be(key);
        domainInvitation.RelayEndpoint.Should().Be(endpoint);
        domainInvitation.RelaySigningPublicKey.Should().Be(signingKey);

        var restoredPayload = PeerInvitationPayload.FromDomain(domainInvitation);
        restoredPayload.Should().Be(original);
    }
}
