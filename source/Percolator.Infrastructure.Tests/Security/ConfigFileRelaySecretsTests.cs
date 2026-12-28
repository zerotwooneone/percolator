namespace Percolator.Infrastructure.Tests.Security;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Security;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Tier-1 coverage for <see cref="RelaySecretsOptions"/> and the config-file
/// providers (D-6): strict file decoding, paths-only rendering, pub/priv
/// consistency probe, and identity pinning.
/// </summary>
[TestFixture]
public sealed class ConfigFileRelaySecretsTests
{
    private string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "perc-relay-secrets-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private string WriteFile(string name, byte[] contents)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, contents);
        return path;
    }

    private (byte[] Priv, byte[] Pub) GeneratePair()
    {
        var (priv, pub) = new SignalCryptoEngine(new CryptographyOptions()).GenerateEphemeralKeyPair();
        var pair = (priv.Span.ToArray(), pub.Span.ToArray());
        priv.Dispose();
        return pair;
    }

    private static byte[] GenerateServerSecretParams() =>
        new ZkgroupCryptographyService().GenerateServerSecretParams().Span.ToArray();

    private RelaySecretsOptions ValidOptions()
    {
        var (priv, pub) = GeneratePair();
        return new RelaySecretsOptions
        {
            SigningPrivateKeyFile = WriteFile("relay-signing.key", priv),
            SigningPublicKeyFile = WriteFile("relay-signing.pub", pub),
            ServerSecretParamsFile = WriteFile("server-secret-params.bin", GenerateServerSecretParams()),
        };
    }

    [Test]
    public void Validate_MissingFile_Throws()
    {
        var options = ValidOptions();
        options.SigningPrivateKeyFile = Path.Combine(_dir, "does-not-exist.key");

        var act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*missing or unreadable*");
    }

    [Test]
    public void Validate_WrongKeyLength_Throws()
    {
        var options = ValidOptions();
        options.SigningPrivateKeyFile = WriteFile("wrong-length.key", RandomNumberGenerator.GetBytes(33));

        var act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*32*");
    }

    [Test]
    public void Validate_Base64EncodedKeyFile_Decodes()
    {
        var options = ValidOptions();
        var (priv, _) = GeneratePair();
        options.SigningPrivateKeyFile = WriteFile("b64.key", System.Text.Encoding.UTF8.GetBytes(Convert.ToBase64String(priv)));

        // 44-char base64 text is not a raw 32-byte key — must decode.
        var act = () => options.Validate();

        act.Should().NotThrow();
    }

    [Test]
    public void ToString_EmitsPathsOnly_NeverContents()
    {
        var options = ValidOptions();
        var secretBytes = File.ReadAllBytes(options.SigningPrivateKeyFile);

        var rendered = options.ToString();

        rendered.Should().Contain(options.SigningPrivateKeyFile);
        rendered.Should().NotContain(Convert.ToBase64String(secretBytes));
        rendered.Should().NotContain(Convert.ToHexString(secretBytes));
    }

    [Test]
    public void Validate_ExpectedIdentityMismatch_Throws()
    {
        var options = ValidOptions();
        options.ExpectedRelayIdentityId = PublicIdentityId.New(); // not derived from the pub file

        var act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*ExpectedRelayIdentityId*");
    }

    [Test]
    public void SigningProvider_MismatchedPair_ThrowsAtConstruction()
    {
        var options = ValidOptions();
        var (otherPriv, _) = GeneratePair();
        options.SigningPrivateKeyFile = WriteFile("other-priv.key", otherPriv); // pub file still pair A

        var act = () => new ConfigFileRelaySigningKeyProvider(options);

        act.Should().Throw<InvalidOperationException>().WithMessage("*inconsistent*");
    }

    [Test]
    public async Task SigningProvider_DerivedIdentity_ServesKeys_OtherIdentity_GetsNull()
    {
        var options = ValidOptions();
        var expectedPub = File.ReadAllBytes(options.SigningPublicKeyFile);
        var derivedId = RelayRegistration.DeriveRelayIdentityId(IdentityKey.FromSpan(expectedPub));

        using var provider = new ConfigFileRelaySigningKeyProvider(options);

        var pub = await provider.GetSigningPublicKeyAsync(derivedId);
        pub!.Span.ToArray().Should().Equal(expectedPub);
        using var priv = await provider.GetSigningPrivateKeyAsync(derivedId);
        priv.Should().NotBeNull();

        (await provider.GetSigningPublicKeyAsync(PublicIdentityId.New())).Should().BeNull();
        (await provider.GetSigningPrivateKeyAsync(PublicIdentityId.New())).Should().BeNull();
    }

    [Test]
    public async Task SigningProvider_ClonesPrivateKeyPerCall_CallerZeroize_Safe()
    {
        var options = ValidOptions();
        var expectedPriv = File.ReadAllBytes(options.SigningPrivateKeyFile);
        var derivedId = RelayRegistration.DeriveRelayIdentityId(
            IdentityKey.FromSpan(File.ReadAllBytes(options.SigningPublicKeyFile)));

        using var provider = new ConfigFileRelaySigningKeyProvider(options);

        var first = await provider.GetSigningPrivateKeyAsync(derivedId);
        first!.Span.ToArray().Should().Equal(expectedPriv);
        first.Zeroize(); // caller contract: owns and destroys its copy
        first.Dispose();

        // The provider's cached master must survive a caller zeroizing its copy.
        using var second = await provider.GetSigningPrivateKeyAsync(derivedId);
        second!.Span.ToArray().Should().Equal(expectedPriv);
    }

    [Test]
    public async Task ParamsProvider_Unpinned_ServesAnyIdentity_Pinned_ThrowsOnMismatch()
    {
        var options = ValidOptions();
        var expectedParams = File.ReadAllBytes(options.ServerSecretParamsFile);
        var provider = new ConfigFileRelayServerSecretParamsProvider(options);

        var paramsBytes = await provider.GetOrCreateAsync(PublicIdentityId.New());
        paramsBytes.Span.ToArray().Should().Equal(expectedParams);

        options.ExpectedRelayIdentityId = PublicIdentityId.New();
        var pinned = new ConfigFileRelayServerSecretParamsProvider(options);

        (await pinned.GetOrCreateAsync(options.ExpectedRelayIdentityId.Value)).Span.ToArray().Should().Equal(expectedParams);
        var act = () => pinned.GetOrCreateAsync(PublicIdentityId.New());
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Test]
    public async Task ParamsProvider_Base64EncodedFile_DecodesAndServes()
    {
        // Regression: a base64 params file fits the raw 1–4096 length window, so
        // sniffing by length misreads it — validation must be structural.
        var options = ValidOptions();
        var rawParams = GenerateServerSecretParams();
        options.ServerSecretParamsFile = WriteFile(
            "params.b64", System.Text.Encoding.UTF8.GetBytes(Convert.ToBase64String(rawParams)));

        var provider = new ConfigFileRelayServerSecretParamsProvider(options);

        var served = await provider.GetOrCreateAsync(PublicIdentityId.New());
        served.Span.ToArray().Should().Equal(rawParams);
    }

    [Test]
    public void Validate_GarbageParamsFile_Throws()
    {
        var options = ValidOptions();
        options.ServerSecretParamsFile = WriteFile("garbage-params.bin", RandomNumberGenerator.GetBytes(64));

        var act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*ServerSecretParams*");
    }
}
