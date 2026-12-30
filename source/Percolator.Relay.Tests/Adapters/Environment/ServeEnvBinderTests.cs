using Percolator.Application.Hosting;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Identities;
using Percolator.Relay.Adapters.Environment;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Tests.Adapters.Environment;

[TestFixture]
public class ServeEnvBinderTests
{
    private readonly SecretFileReader _secrets = new();
    private string _tempDir = null!;
    private string _passwordFile = null!;
    private string _signingPrivateKeyFile = null!;
    private string _signingPublicKeyFile = null!;
    private string _serverSecretParamsFile = null!;
    private string _blobRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"t2c-serve-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _passwordFile = WriteSecretFile("pg-password", "pgpw\n");
        _signingPrivateKeyFile = WriteSecretFile("signing-private.key", new byte[32]);
        _signingPublicKeyFile = WriteSecretFile("signing-public.key", new byte[32]);
        _serverSecretParamsFile = WriteSecretFile("server-secret-params.bin", new byte[64]);
        _blobRoot = Path.Combine(_tempDir, "blobs"); // deliberately absent — binder must EnsureCreated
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
    public void Bind_WithMinimalRequiredEnv_SucceedsWithDocumentedDefaults()
    {
        var result = ServeEnvBinder.Bind(Env(ValidVars()), _secrets);

        result.IsSuccess.Should().BeTrue();
        var bundle = result.Value;
        bundle.BindEndpoint.Port.Value.Should().Be(5100);
        bundle.BindEndpoint.Address.Should().Be(System.Net.IPAddress.Any);
        bundle.Stun.Port.Should().Be(3478);
        bundle.Stun.BindAddress.Should().Be(bundle.BindEndpoint.Address);
        bundle.Secrets.SigningPrivateKeyFile.Should().Be(_signingPrivateKeyFile);
        bundle.Secrets.SigningPublicKeyFile.Should().Be(_signingPublicKeyFile);
        bundle.Secrets.ServerSecretParamsFile.Should().Be(_serverSecretParamsFile);
        bundle.IdentityPin.Should().BeOfType<RelayIdentityPin.Unpinned>();
        bundle.HostingPolicy.RegistrationStrategy.Should().Be(RelayRegistrationStrategy.ApprovalRequired);
        bundle.HostingPolicy.AutoApproveLocalhost.Should().BeFalse();
        bundle.HostingPolicy.EnabledFeatures.Should().Be(RelayFeatureFlags.All);
        bundle.HostingPolicy.MaxMailboxes.Should().Be(RelayHostingPolicy.DefaultMaxMailboxes);
        bundle.HostingPolicy.MaxMailboxBytes.Should().Be(RelayHostingPolicy.DefaultMaxMailboxBytes);
        bundle.HostingPolicy.EnvelopeTtl.Should().Be(RelayHostingPolicy.DefaultEnvelopeTtl);
        bundle.HostingPolicy.MaxPendingRegistrations.Should().Be(RelayHostingPolicy.DefaultMaxPendingRegistrations);
        bundle.HostingPolicy.PendingRegistrationTtl.Should().Be(RelayHostingPolicy.DefaultPendingRegistrationTtl);
        bundle.RateLimit.MaxRequestsPerMinute.Should().Be(120);
        bundle.RateLimit.Window.Should().Be(TimeSpan.FromMinutes(1));
        bundle.TransportLimits.MaxConcurrentConnections.Should().Be(TransportLimits.DefaultMaxConcurrentConnections);
        bundle.TransportLimits.TlsHandshakeTimeout.Should().Be(TransportLimits.DefaultTlsHandshakeTimeout);
        bundle.BlobRoot.Path.Should().Be(_blobRoot);
        bundle.BlobLimits.MaxQuotaBytes.Should().Be(5L * 1024 * 1024 * 1024);
        bundle.BlobLimits.Ttl.Should().Be(TimeSpan.FromDays(30));
        bundle.MigrationPolicy.Should().Be(StartupMigrationPolicy.ApplyMigrations);
        bundle.Postgres.Database.Should().Be("relaydb");
    }

    [Test]
    public void Bind_EnsuresBlobRootDirectoryExists()
    {
        var result = ServeEnvBinder.Bind(Env(ValidVars()), _secrets);

        result.IsSuccess.Should().BeTrue();
        Directory.Exists(_blobRoot).Should().BeTrue();
    }

    [TestCase(ServeEnvBinder.TransportPortKey)]
    [TestCase(ServeEnvBinder.SigningPrivateKeyFileKey)]
    [TestCase(ServeEnvBinder.SigningPublicKeyFileKey)]
    [TestCase(ServeEnvBinder.ServerSecretParamsFileKey)]
    [TestCase(ServeEnvBinder.BlobRootKey)]
    public void Bind_WhenRequiredVarMissing_ReturnsConfigMissing(string key)
    {
        var vars = ValidVars();
        vars.Remove(key);

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigMissing);
    }

    [Test]
    public void Bind_WhenPostgresRequiredVarMissing_PropagatesConfigMissing()
    {
        var vars = ValidVars();
        vars.Remove(PostgresEnvBinder.DatabaseKey);

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigMissing);
    }

    [TestCase("0")]
    [TestCase("65536")]
    [TestCase("abc")]
    public void Bind_WhenTransportPortMalformed_ReturnsConfigInvalid(string port)
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.TransportPortKey] = port;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("443")]
    [TestCase("5099")]
    [TestCase("5200")]
    public void Bind_WhenTransportPortOutsideCanonicalRange_ReturnsConfigInvalid(string port)
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.TransportPortKey] = port;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("0")]
    [TestCase("-1")]
    [TestCase("abc")]
    public void Bind_WhenStunPortMalformed_ReturnsConfigInvalid(string port)
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.StunPortKey] = port;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [Test]
    public void Bind_WhenSecretFileMissingOnDisk_ReturnsSecretFileUnreadable()
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.SigningPrivateKeyFileKey] = Path.Combine(_tempDir, "absent.key");

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.SecretFileUnreadable);
    }

    [Test]
    public void Bind_WhenSecretPathNotRooted_ReturnsConfigInvalid()
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.SigningPrivateKeyFileKey] = "secrets/relative.key";

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [Test]
    public void Bind_WhenRelayIdentityIdValid_PinsIdentityAndOptions()
    {
        var id = PublicIdentityId.New();
        var vars = ValidVars();
        vars[EnvParsing.RelayIdentityIdKey] = id.ToString();

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.IdentityPin.Should().BeOfType<RelayIdentityPin.Pinned>()
            .Which.IdentityId.Should().Be(id);
        result.Value.Secrets.ExpectedRelayIdentityId.Should().Be(id);
    }

    [TestCase("not-a-guid")]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public void Bind_WhenRelayIdentityIdMalformed_ReturnsConfigInvalid(string raw)
    {
        var vars = ValidVars();
        vars[EnvParsing.RelayIdentityIdKey] = raw;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("Open", RelayRegistrationStrategy.Open)]
    [TestCase("closed", RelayRegistrationStrategy.Closed)]
    public void Bind_WithValidRegistrationStrategy_BindsIt(string raw, RelayRegistrationStrategy expected)
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.RegistrationStrategyKey] = raw;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.HostingPolicy.RegistrationStrategy.Should().Be(expected);
    }

    [TestCase("bogus")]
    [TestCase("7")]
    public void Bind_WhenRegistrationStrategyMalformed_ReturnsConfigInvalid(string raw)
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.RegistrationStrategyKey] = raw;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase("PreKeys,Profiles", RelayFeatureFlags.PreKeys | RelayFeatureFlags.Profiles)]
    [TestCase("all", RelayFeatureFlags.All)]
    public void Bind_WithValidFeatures_BindsThem(string raw, RelayFeatureFlags expected)
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.FeaturesKey] = raw;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.HostingPolicy.EnabledFeatures.Should().Be(expected);
    }

    [TestCase("bogus")]
    [TestCase("128")] // undefined flag bit
    public void Bind_WhenFeaturesMalformed_ReturnsConfigInvalid(string raw)
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.FeaturesKey] = raw;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase(ServeEnvBinder.PolicyMaxMailboxesKey, "0")]
    [TestCase(ServeEnvBinder.PolicyMaxMailboxesKey, "-1")]
    [TestCase(ServeEnvBinder.PolicyMaxMailboxesKey, "abc")]
    [TestCase(ServeEnvBinder.PolicyMaxMailboxBytesKey, "0")]
    [TestCase(ServeEnvBinder.PolicyMaxMailboxBytesKey, "abc")]
    [TestCase(ServeEnvBinder.PolicyEnvelopeTtlKey, "0")]
    [TestCase(ServeEnvBinder.PolicyEnvelopeTtlKey, "-86400")]
    [TestCase(ServeEnvBinder.PolicyEnvelopeTtlKey, "abc")]
    [TestCase(ServeEnvBinder.PolicyMaxPendingRegistrationsKey, "0")]
    [TestCase(ServeEnvBinder.PolicyMaxPendingRegistrationsKey, "-3")]
    [TestCase(ServeEnvBinder.PolicyMaxPendingRegistrationsKey, "abc")]
    [TestCase(ServeEnvBinder.PolicyPendingRegistrationTtlKey, "0")]
    [TestCase(ServeEnvBinder.PolicyPendingRegistrationTtlKey, "-3600")]
    [TestCase(ServeEnvBinder.PolicyPendingRegistrationTtlKey, "abc")]
    public void Bind_WhenPolicyBoundMalformed_ReturnsConfigInvalid(string key, string raw)
    {
        var vars = ValidVars();
        vars[key] = raw;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [Test]
    public void Bind_WithValidPolicyBounds_BindsThem()
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.PolicyMaxMailboxesKey] = "4096";
        vars[ServeEnvBinder.PolicyMaxMailboxBytesKey] = "134217728";
        vars[ServeEnvBinder.PolicyEnvelopeTtlKey] = "604800";
        vars[ServeEnvBinder.PolicyMaxPendingRegistrationsKey] = "250";
        vars[ServeEnvBinder.PolicyPendingRegistrationTtlKey] = "259200";

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.HostingPolicy.MaxMailboxes.Should().Be(4096);
        result.Value.HostingPolicy.MaxMailboxBytes.Should().Be(134217728L);
        result.Value.HostingPolicy.EnvelopeTtl.Should().Be(TimeSpan.FromDays(7));
        result.Value.HostingPolicy.MaxPendingRegistrations.Should().Be(250);
        result.Value.HostingPolicy.PendingRegistrationTtl.Should().Be(TimeSpan.FromDays(3));
    }

    [TestCase(ServeEnvBinder.RateLimitMaxRequestsPerMinuteKey, "0")]
    [TestCase(ServeEnvBinder.RateLimitMaxRequestsPerMinuteKey, "abc")]
    [TestCase(ServeEnvBinder.RateLimitWindowKey, "0")]
    [TestCase(ServeEnvBinder.RateLimitWindowKey, "-60")]
    [TestCase(ServeEnvBinder.RateLimitWindowKey, "abc")]
    public void Bind_WhenRateLimitBoundMalformed_ReturnsConfigInvalid(string key, string raw)
    {
        var vars = ValidVars();
        vars[key] = raw;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [TestCase(ServeEnvBinder.LimitsMaxConcurrentConnectionsKey, "0")]
    [TestCase(ServeEnvBinder.LimitsMaxConcurrentConnectionsKey, "-1")]
    [TestCase(ServeEnvBinder.LimitsMaxConcurrentConnectionsKey, "abc")]
    [TestCase(ServeEnvBinder.LimitsMaxStreamsPerConnectionKey, "0")]
    [TestCase(ServeEnvBinder.LimitsMaxStreamsPerConnectionKey, "abc")]
    [TestCase(ServeEnvBinder.LimitsInitialConnectionWindowSizeKey, "-1")]
    [TestCase(ServeEnvBinder.LimitsInitialStreamWindowSizeKey, "0")]
    [TestCase(ServeEnvBinder.LimitsKeepAlivePingDelayKey, "0")]
    [TestCase(ServeEnvBinder.LimitsKeepAlivePingDelayKey, "abc")]
    [TestCase(ServeEnvBinder.LimitsKeepAlivePingTimeoutKey, "-20")]
    [TestCase(ServeEnvBinder.LimitsMaxReceiveMessageSizeKey, "0")]
    [TestCase(ServeEnvBinder.LimitsMaxReceiveMessageSizeKey, "abc")]
    public void Bind_WhenLimitsBoundMalformedOrNonPositive_ReturnsConfigInvalid(string key, string raw)
    {
        var vars = ValidVars();
        vars[key] = raw;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [Test]
    public void Bind_WithValidLimits_BindsThemIntoTransportLimits()
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.LimitsMaxConcurrentConnectionsKey] = "2000";
        vars[ServeEnvBinder.LimitsMaxStreamsPerConnectionKey] = "512";
        vars[ServeEnvBinder.LimitsInitialConnectionWindowSizeKey] = "16777216";
        vars[ServeEnvBinder.LimitsInitialStreamWindowSizeKey] = "1048576";
        vars[ServeEnvBinder.LimitsMaxReceiveMessageSizeKey] = "8388608";
        vars[ServeEnvBinder.LimitsKeepAlivePingDelayKey] = "30";
        vars[ServeEnvBinder.LimitsKeepAlivePingTimeoutKey] = "20";
        vars[ServeEnvBinder.LimitsTlsHandshakeTimeoutKey] = "15";

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.TransportLimits.MaxConcurrentConnections.Should().Be(2000);
        result.Value.TransportLimits.MaxStreamsPerConnection.Should().Be(512);
        result.Value.TransportLimits.InitialConnectionWindowSize.Should().Be(16777216);
        result.Value.TransportLimits.InitialStreamWindowSize.Should().Be(1048576);
        result.Value.TransportLimits.MaxReceiveMessageSize.Should().Be(8388608);
        result.Value.TransportLimits.KeepAlivePingDelay.Should().Be(TimeSpan.FromSeconds(30));
        result.Value.TransportLimits.KeepAlivePingTimeout.Should().Be(TimeSpan.FromSeconds(20));
        result.Value.TransportLimits.TlsHandshakeTimeout.Should().Be(TimeSpan.FromSeconds(15));
    }

    [TestCase(ServeEnvBinder.BlobMaxQuotaBytesKey, "0")]
    [TestCase(ServeEnvBinder.BlobMaxQuotaBytesKey, "-1")]
    [TestCase(ServeEnvBinder.BlobMaxQuotaBytesKey, "abc")]
    [TestCase(ServeEnvBinder.BlobTtlKey, "0")]
    [TestCase(ServeEnvBinder.BlobTtlKey, "abc")]
    public void Bind_WhenBlobBoundMalformed_ReturnsConfigInvalid(string key, string raw)
    {
        var vars = ValidVars();
        vars[key] = raw;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [Test]
    public void Bind_WhenBlobRootNotRooted_ReturnsConfigInvalid()
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.BlobRootKey] = "relative/blobs";

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        AssertFailure(result, RelayHostErrorCodes.ConfigInvalid);
    }

    [Test]
    public void Bind_WithSkipMigrations_BindsPolicy()
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.MigrationPolicyKey] = "SkipMigrations";

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

        result.IsSuccess.Should().BeTrue();
        result.Value.MigrationPolicy.Should().Be(StartupMigrationPolicy.SkipMigrations);
    }

    [TestCase("bogus")]
    [TestCase("3")]
    public void Bind_WhenMigrationPolicyMalformed_ReturnsConfigInvalid(string raw)
    {
        var vars = ValidVars();
        vars[ServeEnvBinder.MigrationPolicyKey] = raw;

        var result = ServeEnvBinder.Bind(Env(vars), _secrets);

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

    private string WriteSecretFile(string name, byte[] contents)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, contents);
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
        [ServeEnvBinder.TransportPortKey] = "5100",
        [ServeEnvBinder.SigningPrivateKeyFileKey] = _signingPrivateKeyFile,
        [ServeEnvBinder.SigningPublicKeyFileKey] = _signingPublicKeyFile,
        [ServeEnvBinder.ServerSecretParamsFileKey] = _serverSecretParamsFile,
        [ServeEnvBinder.BlobRootKey] = _blobRoot,
    };

    private static IEnvVarSource Env(IReadOnlyDictionary<string, string>? vars = null) =>
        new DictionaryEnvVarSource(vars);

    private static void AssertFailure(DomainResult<ServeBundle> result, string code)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(code);
    }
}
