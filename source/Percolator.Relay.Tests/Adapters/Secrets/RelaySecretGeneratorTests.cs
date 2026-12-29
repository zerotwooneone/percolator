using System;
using System.IO;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Relay.Adapters.Secrets;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Adapters.Secrets;

/// <summary>
/// <see cref="RelaySecretGenerator"/> exercises the real libsignal generation
/// path (same shim the host uses) — no faked key material.
/// </summary>
[TestFixture]
public sealed class RelaySecretGeneratorTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"rsg-{Guid.NewGuid():N}");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static WritableDirectoryPath Dir(string path) =>
        WritableDirectoryPath.Create(path).Value;

    [Test]
    public void GenerateToDirectory_WritesThreeSecretFiles_AndDerivesIdentity()
    {
        var result = RelaySecretGenerator.GenerateToDirectory(Dir(_tempDir));

        result.IsSuccess.Should().BeTrue();
        result.Value.IsValid.Should().BeTrue();

        var priv = Path.Combine(_tempDir, RelaySecretGenerator.SigningPrivateKeyFileName);
        var pub = Path.Combine(_tempDir, RelaySecretGenerator.SigningPublicKeyFileName);
        var prm = Path.Combine(_tempDir, RelaySecretGenerator.ServerSecretParamsFileName);

        File.Exists(priv).Should().BeTrue();
        File.Exists(pub).Should().BeTrue();
        File.Exists(prm).Should().BeTrue();

        new FileInfo(priv).Length.Should().Be(32);
        new FileInfo(pub).Length.Should().Be(32);
        new FileInfo(prm).Length.Should().BeGreaterThan(100);

        // Identity printed must equal the identity derived from the public key.
        var expected = RelayRegistration.DeriveRelayIdentityId(
            IdentityKey.FromSpan(File.ReadAllBytes(pub)));
        result.Value.Should().Be(expected);
    }

    [Test]
    public void GenerateToDirectory_OnLinux_SetsMode0400()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("Unix file modes only apply on Linux");
        }

        RelaySecretGenerator.GenerateToDirectory(Dir(_tempDir));

        foreach (var name in new[]
        {
            RelaySecretGenerator.SigningPrivateKeyFileName,
            RelaySecretGenerator.SigningPublicKeyFileName,
            RelaySecretGenerator.ServerSecretParamsFileName,
        })
        {
            var mode = File.GetUnixFileMode(Path.Combine(_tempDir, name));
            (mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                     UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute))
                .Should().Be(UnixFileMode.None, $"{name} must satisfy SecretFileReader's no-group/world gate");
        }
    }

    [Test]
    public void GenerateToDirectory_RefusesToOverwriteExistingFiles()
    {
        var first = RelaySecretGenerator.GenerateToDirectory(Dir(_tempDir));
        first.IsSuccess.Should().BeTrue();

        var privBefore = File.ReadAllBytes(
            Path.Combine(_tempDir, RelaySecretGenerator.SigningPrivateKeyFileName));

        var second = RelaySecretGenerator.GenerateToDirectory(Dir(_tempDir));

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be(RelayHostErrorCodes.ConfigInvalid);
        File.ReadAllBytes(Path.Combine(_tempDir, RelaySecretGenerator.SigningPrivateKeyFileName))
            .Should().Equal(privBefore, "existing key material must never be clobbered");
    }

    [Test]
    public void GenerateToDirectory_TwoRunsProduceDistinctIdentities()
    {
        var dirB = _tempDir + "-b";
        try
        {
            var a = RelaySecretGenerator.GenerateToDirectory(Dir(_tempDir));
            var b = RelaySecretGenerator.GenerateToDirectory(Dir(dirB));

            a.Value.Should().NotBe(b.Value, "each init must mint a fresh keypair/identity");
        }
        finally
        {
            if (Directory.Exists(dirB))
            {
                Directory.Delete(dirB, recursive: true);
            }
        }
    }
}
