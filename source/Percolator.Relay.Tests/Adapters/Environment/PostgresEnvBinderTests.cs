using Npgsql;
using Percolator.Domain.Common;
using Percolator.Infrastructure.Postgres;
using Percolator.Relay.Adapters.Environment;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Adapters.Environment;

[TestFixture]
public class PostgresEnvBinderTests
{
    private readonly SecretFileReader _secrets = new();
    private string _tempDir = null!;
    private string _passwordFile = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"t2c-pg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _passwordFile = WriteSecretFile("pg-password", "sup3r-secret\n");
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
    public void Bind_WithMinimalRequiredEnv_SucceedsWithDefaultsAndLoadedPassword()
    {
        var result = PostgresEnvBinder.Bind(Env(ValidVars()), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.Host.Should().Be("localhost");
        result.Value.Port.Should().Be(5432);
        result.Value.Database.Should().Be("relaydb");
        result.Value.Username.Should().Be("relay");
        result.Value.Password.Should().Be("sup3r-secret");
        result.Value.SslMode.Should().Be(SslMode.Require);
        result.Value.MaxPoolSize.Should().Be(20);
        result.Value.CommandTimeout.Should().Be(TimeSpan.FromSeconds(30));
        result.Value.ConnectTimeout.Should().Be(TimeSpan.FromSeconds(15));
        result.Value.AllowInsecureLoopback.Should().BeFalse();
    }

    [TestCase(PostgresEnvBinder.DatabaseKey)]
    [TestCase(PostgresEnvBinder.UsernameKey)]
    [TestCase(PostgresEnvBinder.PasswordFileKey)]
    public void Bind_WhenRequiredVarMissing_ReturnsConfigMissing(string key)
    {
        var vars = ValidVars();
        vars.Remove(key);

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigMissing);
    }

    [TestCase(PostgresEnvBinder.DatabaseKey)]
    [TestCase(PostgresEnvBinder.UsernameKey)]
    [TestCase(PostgresEnvBinder.PasswordFileKey)]
    public void Bind_WhenRequiredVarBlank_ReturnsConfigMissing(string key)
    {
        var vars = ValidVars();
        vars[key] = "   ";

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigMissing);
    }

    [TestCase(PostgresEnvBinder.PortKey, "0")]
    [TestCase(PostgresEnvBinder.PortKey, "65536")]
    [TestCase(PostgresEnvBinder.PortKey, "-1")]
    [TestCase(PostgresEnvBinder.PortKey, "abc")]
    [TestCase(PostgresEnvBinder.MaxPoolSizeKey, "0")]
    [TestCase(PostgresEnvBinder.MaxPoolSizeKey, "-20")]
    [TestCase(PostgresEnvBinder.MaxPoolSizeKey, "abc")]
    [TestCase(PostgresEnvBinder.CommandTimeoutKey, "0")]
    [TestCase(PostgresEnvBinder.CommandTimeoutKey, "-30")]
    [TestCase(PostgresEnvBinder.CommandTimeoutKey, "abc")]
    [TestCase(PostgresEnvBinder.ConnectTimeoutKey, "0")]
    [TestCase(PostgresEnvBinder.ConnectTimeoutKey, "abc")]
    public void Bind_WhenNumericVarMalformedOrOutOfRange_ReturnsConfigInvalid(string key, string value)
    {
        var vars = ValidVars();
        vars[key] = value;

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("Require", SslMode.Require)]
    [TestCase("VerifyFull", SslMode.VerifyFull)]
    [TestCase("verifyca", SslMode.VerifyCA)]
    public void Bind_WithValidSslMode_BindsIt(string raw, SslMode expected)
    {
        var vars = ValidVars();
        vars[PostgresEnvBinder.SslModeKey] = raw;

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.SslMode.Should().Be(expected);
    }

    [TestCase("bogus")]
    [TestCase("7")]
    public void Bind_WhenSslModeMalformed_ReturnsConfigInvalid(string raw)
    {
        var vars = ValidVars();
        vars[PostgresEnvBinder.SslModeKey] = raw;

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("postgres.internal")]
    [TestCase("192.168.10.5")]
    [TestCase("postgres")] // compose service name — non-loopback
    public void Bind_WhenSslModeDisableWithNonLoopbackHost_ReturnsConfigInvalid(string host)
    {
        var vars = ValidVars();
        vars[PostgresEnvBinder.HostKey] = host;
        vars[PostgresEnvBinder.SslModeKey] = "Disable";

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("127.0.0.1")]
    [TestCase("localhost")]
    [TestCase("::1")]
    public void Bind_WhenSslModeDisableWithLoopbackHost_SucceedsWithLoopbackAllowance(string host)
    {
        var vars = ValidVars();
        vars[PostgresEnvBinder.HostKey] = host;
        vars[PostgresEnvBinder.SslModeKey] = "Disable";

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.SslMode.Should().Be(SslMode.Disable);
        result.Value.AllowInsecureLoopback.Should().BeTrue();
    }

    [Test]
    public void Bind_WhenInlinePasswordEnvPresent_ReturnsConfigInvalid()
    {
        var vars = ValidVars();
        vars[PostgresEnvBinder.PasswordKey] = "s3cret";

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("pw\n", "pw")]
    [TestCase("pw\r\n", "pw")]
    [TestCase("pw", "pw")]
    [TestCase("pw\n\n", "pw")]
    [TestCase("pw\r\n\r\n", "pw")]
    public void Bind_WhenPasswordFileHasTrailingNewlines_TrimsThem(string contents, string expected)
    {
        var vars = ValidVars();
        vars[PostgresEnvBinder.PasswordFileKey] = WriteSecretFile("pw-trim", contents);

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.Password.Should().Be(expected);
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("\r\n")]
    public void Bind_WhenPasswordFileEmptyOrWhitespaceOnly_ReturnsSecretFileUnreadable(string contents)
    {
        var vars = ValidVars();
        vars[PostgresEnvBinder.PasswordFileKey] = WriteSecretFile("pw-empty", contents);

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.SecretFileUnreadable);
    }

    [Test]
    public void Bind_WhenPasswordFileDoesNotExist_ReturnsSecretFileUnreadable()
    {
        var vars = ValidVars();
        vars[PostgresEnvBinder.PasswordFileKey] = Path.Combine(_tempDir, "no-such-file");

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.SecretFileUnreadable);
    }

    [Test]
    public void Bind_WhenPasswordFilePathNotRooted_ReturnsConfigInvalid()
    {
        var vars = ValidVars();
        vars[PostgresEnvBinder.PasswordFileKey] = "relative/secrets/pw";

        var result = PostgresEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    private string WriteSecretFile(string name, string contents)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, contents);
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    private Dictionary<string, string> ValidVars() => new()
    {
        [PostgresEnvBinder.DatabaseKey] = "relaydb",
        [PostgresEnvBinder.UsernameKey] = "relay",
        [PostgresEnvBinder.PasswordFileKey] = _passwordFile,
    };

    private static IEnvVarSource Env(IReadOnlyDictionary<string, string>? vars = null) =>
        new DictionaryEnvVarSource(vars);

    private static void AssertFailure(DomainResult<PostgresRelayStorageOptions> result, string code)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(code);
    }
}
