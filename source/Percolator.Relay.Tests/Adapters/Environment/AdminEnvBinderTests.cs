using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Relay.Adapters.Environment;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Adapters.Environment;

[TestFixture]
public class AdminEnvBinderTests
{
    private readonly SecretFileReader _secrets = new();
    private string _tempDir = null!;
    private string _passwordFile = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"t2c-admin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _passwordFile = Path.Combine(_tempDir, "pg-password");
        File.WriteAllText(_passwordFile, "pgpw\n");
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(_passwordFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [TearDown]
    public void TearDown()
    {
        if (_tempDir is not null && Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Test]
    public void Bind_WithPostgresEnvAndRelayIdentity_SucceedsWithoutAnyServeOnlyEnv()
    {
        // The valid env carries NO secrets/STUN/blob/transport/limit keys —
        // admin isolation is proven by their absence (§1.1 #5, §4.3).
        var id = PublicIdentityId.New();
        var vars = PostgresVars();
        vars[EnvParsing.RelayIdentityIdKey] = id.ToString();

        var result = AdminEnvBinder.Bind(new DictionaryEnvVarSource(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.RelayIdentityId.Should().Be(id);
        result.Value.Postgres.Database.Should().Be("relaydb");
    }

    [Test]
    public void Bind_WhenRelayIdentityIdMissing_ReturnsConfigMissing()
    {
        var result = AdminEnvBinder.Bind(new DictionaryEnvVarSource(PostgresVars()), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigMissing);
    }

    [TestCase("not-a-guid")]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public void Bind_WhenRelayIdentityIdMalformed_ReturnsConfigInvalid(string raw)
    {
        var vars = PostgresVars();
        vars[EnvParsing.RelayIdentityIdKey] = raw;

        var result = AdminEnvBinder.Bind(new DictionaryEnvVarSource(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase(PostgresEnvBinder.DatabaseKey)]
    [TestCase(PostgresEnvBinder.UsernameKey)]
    [TestCase(PostgresEnvBinder.PasswordFileKey)]
    public void Bind_WhenPostgresRequiredVarMissing_PropagatesConfigMissing(string key)
    {
        var vars = PostgresVars();
        vars.Remove(key);
        vars[EnvParsing.RelayIdentityIdKey] = PublicIdentityId.New().ToString();

        var result = AdminEnvBinder.Bind(new DictionaryEnvVarSource(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigMissing);
    }

    [Test]
    public void Bind_WhenIdentityUnset_DerivesFromMountedPublicKey()
    {
        // Fallback: SECRETS__SIGNINGPUBLICKEYFILE alone must yield the same
        // identity that `serve`/`identity` derive — no private key touched.
        var keyDir = Path.Combine(_tempDir, "keys");
        var generated = Percolator.Relay.Adapters.Secrets.RelaySecretGenerator
            .GenerateToDirectory(WritableDirectoryPath.Create(keyDir).Value);
        generated.IsSuccess.Should().BeTrue();

        var vars = PostgresVars();
        vars[ServeEnvBinder.SigningPublicKeyFileKey] = Path.Combine(
            keyDir, Percolator.Relay.Adapters.Secrets.RelaySecretGenerator.SigningPublicKeyFileName);

        var result = AdminEnvBinder.Bind(new DictionaryEnvVarSource(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.RelayIdentityId.Should().Be(generated.Value);
    }

    [Test]
    public void Bind_ExplicitIdentityId_WinsOverPublicKeyFile()
    {
        var keyDir = Path.Combine(_tempDir, "keys");
        Percolator.Relay.Adapters.Secrets.RelaySecretGenerator
            .GenerateToDirectory(WritableDirectoryPath.Create(keyDir).Value);

        var id = PublicIdentityId.New();
        var vars = PostgresVars();
        vars[EnvParsing.RelayIdentityIdKey] = id.ToString();
        vars[ServeEnvBinder.SigningPublicKeyFileKey] = Path.Combine(
            keyDir, Percolator.Relay.Adapters.Secrets.RelaySecretGenerator.SigningPublicKeyFileName);

        var result = AdminEnvBinder.Bind(new DictionaryEnvVarSource(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.RelayIdentityId.Should().Be(id, "the explicit pin takes precedence over derivation");
    }

    private Dictionary<string, string> PostgresVars() => new()
    {
        [PostgresEnvBinder.DatabaseKey] = "relaydb",
        [PostgresEnvBinder.UsernameKey] = "relay",
        [PostgresEnvBinder.PasswordFileKey] = _passwordFile,
    };

    private static void AssertFailure(DomainResult<AdminBundle> result, string code)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(code);
    }
}
