namespace Percolator.Infrastructure.Tests.Security;

using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Security;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Native round-trip tests for the Signal.Interop-backed zkgroup service. Every test exercises
/// real libsignal primitives: server-side issuance, client-side reception/presentation, and
/// relay-side verification — no proof-format internals are assumed.
/// </summary>
[TestFixture]
public sealed class ZkgroupCryptographyServiceTests
{
    private readonly ZkgroupCryptographyService _service = new();

    private static ulong MidnightFor(DateTimeOffset time) =>
        (ulong)(time.ToUnixTimeSeconds() / 86400) * 86400;

    private (ServerSecretParamsBytes Secret, ServerPublicParamsBytes Public) CreateServerParams()
    {
        var secret = _service.GenerateServerSecretParams();
        var pub = _service.GetServerPublicParams(secret);
        return (secret, pub);
    }

    private AuthCredentialBytes IssueAndReceive(
        PublicIdentityId aci,
        ulong redemptionTime,
        ServerSecretParamsBytes serverSecret,
        ServerPublicParamsBytes serverPublic)
    {
        var issuance = _service.IssueAuthCredential(aci, redemptionTime, serverSecret);
        issuance.IsSuccess.Should().BeTrue($"issuance should succeed: {issuance.Error.Description}");

        var received = _service.ReceiveAuthCredential(issuance.Value!, aci, redemptionTime, serverPublic);
        received.IsSuccess.Should().BeTrue($"reception should succeed: {received.Error.Description}");
        return received.Value!;
    }

    [Test]
    public void GenerateGroupMaterial_ProducesConsistentMaterial()
    {
        var material = _service.GenerateGroupMaterial();

        material.MasterKey.Span.Length.Should().Be(32);
        material.PublicParams.Span.Length.Should().BeGreaterThan(0);
        material.BlobKey.Span.Length.Should().Be(32);

        // Derived public params from the master key must be identical — deterministic derivation.
        var derivedParams = _service.DerivePublicParams(material.MasterKey);
        derivedParams.Span.ToArray().Should().Equal(material.PublicParams.Span.ToArray());

        var derivedBlobKey = _service.DeriveBlobKey(material.MasterKey);
        derivedBlobKey.Span.ToArray().Should().Equal(material.BlobKey.Span.ToArray());

        // A second generation produces different material (randomness is fresh).
        var other = _service.GenerateGroupMaterial();
        other.MasterKey.Span.ToArray().Should().NotEqual(material.MasterKey.Span.ToArray());
    }

    [Test]
    public void EncryptDecryptAci_RoundTrips()
    {
        var material = _service.GenerateGroupMaterial();
        var aci = PublicIdentityId.New();

        var ciphertext = _service.EncryptAci(material.MasterKey, aci);
        ciphertext.Span.Length.Should().Be(65);

        var decrypted = _service.DecryptAci(material.MasterKey, ciphertext);
        decrypted.IsSuccess.Should().BeTrue();
        decrypted.Value!.Value.Should().Be(aci.Value);
    }

    [Test]
    public void EncryptAci_IsDeterministic()
    {
        var material = _service.GenerateGroupMaterial();
        var aci = PublicIdentityId.New();

        var first = _service.EncryptAci(material.MasterKey, aci);
        var second = _service.EncryptAci(material.MasterKey, aci);

        first.Span.ToArray().Should().Equal(second.Span.ToArray(),
            "encrypted UUID ciphertexts must be deterministic — equality of ciphertexts is equality of members");
    }

    [Test]
    public void DecryptAci_WithWrongMasterKey_Fails()
    {
        var material = _service.GenerateGroupMaterial();
        var wrongMaterial = _service.GenerateGroupMaterial();
        var aci = PublicIdentityId.New();

        var ciphertext = _service.EncryptAci(material.MasterKey, aci);
        var decrypted = _service.DecryptAci(wrongMaterial.MasterKey, ciphertext);
        decrypted.IsFailure.Should().BeTrue();
    }

    [Test]
    public void IssueReceivePresentVerify_FullRoundTrip_Succeeds()
    {
        var (serverSecret, serverPublic) = CreateServerParams();
        var material = _service.GenerateGroupMaterial();
        var aci = PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;
        var redemptionTime = MidnightFor(now);

        var credential = IssueAndReceive(aci, redemptionTime, serverSecret, serverPublic);
        var presentation = _service.PresentAuthCredential(credential, serverPublic, material.MasterKey);
        presentation.Span.Length.Should().BeGreaterThan(0);

        var verify = _service.VerifyPresentation(presentation, serverSecret, material.PublicParams, now);
        verify.IsSuccess.Should().BeTrue($"verification should succeed: {verify.Error.Description}");

        // The verified ciphertext must be the deterministic encryption of the presenter's ACI.
        var expectedCiphertext = _service.EncryptAci(material.MasterKey, aci);
        verify.Value!.Span.ToArray().Should().Equal(expectedCiphertext.Span.ToArray());
    }

    [Test]
    public void VerifyPresentation_YesterdayRedemption_VerifiesWithinWindow()
    {
        var (serverSecret, serverPublic) = CreateServerParams();
        var material = _service.GenerateGroupMaterial();
        var aci = PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;

        // Credential issued at yesterday's midnight — inside the 2-day acceptance window.
        var yesterdayRedemption = MidnightFor(now) - 86400;
        var credential = IssueAndReceive(aci, yesterdayRedemption, serverSecret, serverPublic);
        var presentation = _service.PresentAuthCredential(credential, serverPublic, material.PublicParams.Length > 0
            ? material.MasterKey
            : material.MasterKey);

        var verify = _service.VerifyPresentation(presentation, serverSecret, material.PublicParams, now);
        verify.IsSuccess.Should().BeTrue();
    }

    [Test]
    public void VerifyPresentation_StaleRedemption_Fails()
    {
        var (serverSecret, serverPublic) = CreateServerParams();
        var material = _service.GenerateGroupMaterial();
        var aci = PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;

        // Credential issued two days before yesterday's window — outside acceptance.
        var staleRedemption = MidnightFor(now) - (3 * 86400);
        var credential = IssueAndReceive(aci, staleRedemption, serverSecret, serverPublic);
        var presentation = _service.PresentAuthCredential(credential, serverPublic, material.MasterKey);

        var verify = _service.VerifyPresentation(presentation, serverSecret, material.PublicParams, now);
        verify.IsFailure.Should().BeTrue();
        verify.Error!.Code.Should().Be("PRESENTATION_VERIFICATION_FAILED");
    }

    [Test]
    public void VerifyPresentation_WrongGroup_Fails()
    {
        var (serverSecret, serverPublic) = CreateServerParams();
        var materialA = _service.GenerateGroupMaterial();
        var materialB = _service.GenerateGroupMaterial();
        var aci = PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;
        var redemptionTime = MidnightFor(now);

        var credential = IssueAndReceive(aci, redemptionTime, serverSecret, serverPublic);

        // Presentation bound to group A must not verify against group B's public params.
        var presentation = _service.PresentAuthCredential(credential, serverPublic, materialA.MasterKey);
        var verify = _service.VerifyPresentation(presentation, serverSecret, materialB.PublicParams, now);
        verify.IsFailure.Should().BeTrue();
    }

    [Test]
    public void VerifyPresentation_WrongServerSecret_Fails()
    {
        var (serverSecretA, serverPublicA) = CreateServerParams();
        var (serverSecretB, _) = CreateServerParams();
        var material = _service.GenerateGroupMaterial();
        var aci = PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;
        var redemptionTime = MidnightFor(now);

        var credential = IssueAndReceive(aci, redemptionTime, serverSecretA, serverPublicA);
        var presentation = _service.PresentAuthCredential(credential, serverPublicA, material.MasterKey);

        // A different relay's secret params must not verify the presentation.
        var verify = _service.VerifyPresentation(presentation, serverSecretB, material.PublicParams, now);
        verify.IsFailure.Should().BeTrue();
    }

    [Test]
    public void VerifyPresentation_TamperedPresentation_Fails()
    {
        var (serverSecret, serverPublic) = CreateServerParams();
        var material = _service.GenerateGroupMaterial();
        var aci = PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;
        var redemptionTime = MidnightFor(now);

        var credential = IssueAndReceive(aci, redemptionTime, serverSecret, serverPublic);
        var presentation = _service.PresentAuthCredential(credential, serverPublic, material.MasterKey);

        var tampered = presentation.Span.ToArray();
        tampered[tampered.Length / 2] ^= 0xFF;

        var verify = _service.VerifyPresentation(
            ZkPresentationBytes.FromSpan(tampered), serverSecret, material.PublicParams, now);
        verify.IsFailure.Should().BeTrue();
    }

    [Test]
    public void ReceiveAuthCredential_WrongServerPublicParams_Fails()
    {
        var (serverSecretA, _) = CreateServerParams();
        var (_, serverPublicB) = CreateServerParams();
        var aci = PublicIdentityId.New();
        var now = DateTimeOffset.UtcNow;
        var redemptionTime = MidnightFor(now);

        var issuance = _service.IssueAuthCredential(aci, redemptionTime, serverSecretA);
        issuance.IsSuccess.Should().BeTrue();

        // Receiving against a different relay's public params must fail the proof-of-correct-issuance.
        var received = _service.ReceiveAuthCredential(issuance.Value!, aci, redemptionTime, serverPublicB);
        received.IsFailure.Should().BeTrue();
    }

    [Test]
    public void DistinctAcis_ProduceDistinctCiphertexts()
    {
        var material = _service.GenerateGroupMaterial();
        var ciphertexts = new HashSet<byte[]>(ByteArrayComparer.Instance);
        for (var i = 0; i < 8; i++)
        {
            ciphertexts.Add(_service.EncryptAci(material.MasterKey, PublicIdentityId.New()).Span.ToArray()).Should().BeTrue();
        }
    }

    private sealed class ByteArrayComparer : IEqualityComparer<byte[]>
    {
        public static readonly ByteArrayComparer Instance = new();
        public bool Equals(byte[]? x, byte[]? y) => x != null && y != null && x.SequenceEqual(y);
        public int GetHashCode(byte[] obj) => obj.Length;
    }
}
