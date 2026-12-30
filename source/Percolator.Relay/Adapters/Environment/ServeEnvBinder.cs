using Percolator.Application.Hosting;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Transport;
using Percolator.Relay.Domain;

namespace Percolator.Relay.Adapters.Environment;

/// <summary>
/// Binds the <c>serve</c>-only <c>PERCOLATOR_RELAY__*</c> surface into a
/// <see cref="ServeBundle"/> (§2.5, §5.4). Fails closed on the first invalid
/// value — binders validate all bounds up front and never rely on options
/// <c>Validate()</c> throwing for control flow.
/// <para>
/// Required: <c>TRANSPORT__PORT</c>, the three <c>SECRETS__*FILE</c> mounts,
/// and <c>BLOBROOT</c> (plus the whole <c>POSTGRES__*</c> block via
/// <see cref="PostgresEnvBinder"/>). Everything else has a documented default.
/// Durations are integer seconds.
/// </para>
/// <para>
/// Defaults: <c>TRANSPORT__BINDADDRESS</c>=0.0.0.0 (all interfaces — the
/// container's only routable posture), <c>STUN__PORT</c>=3478 (RFC 5389
/// standard port; the responder binds it only when the SwarmTracker feature
/// is enabled), <c>REGISTRATIONSTRATEGY</c>=ApprovalRequired (host-managed),
/// <c>FEATURES</c>=All, <c>MIGRATIONPOLICY</c>=ApplyMigrations,
/// <c>BLOBS__MAXQUOTABYTES</c>=5 GiB, <c>BLOBS__TTL</c>=30 d.
/// <c>AUTOAPPROVELOCALHOST</c> is never env-exposed — pinned
/// <see langword="false"/> in code (§3.4).
/// </para>
/// <para>
/// Phase-1 boundary: secret <em>paths</em> get existence/readability/mode
/// checks here; their contents are decoded later by
/// <c>AddConfigFileRelaySecrets</c>/<c>RelaySecretsOptions.Validate()</c>. The
/// blob root's <c>EnsureCreated</c> is the one permitted side effect (§2.1) —
/// confined to this adapter.
/// </para>
/// </summary>
internal static class ServeEnvBinder
{
    private const string Prefix = "PERCOLATOR_RELAY__";

    internal const string TransportPortKey = Prefix + "TRANSPORT__PORT";
    internal const string TransportBindAddressKey = Prefix + "TRANSPORT__BINDADDRESS";
    internal const string StunPortKey = Prefix + "STUN__PORT";

    internal const string SigningPublicKeyFileKey = Prefix + "SECRETS__SIGNINGPUBLICKEYFILE";
    internal const string SigningPrivateKeyFileKey = Prefix + "SECRETS__SIGNINGPRIVATEKEYFILE";
    internal const string ServerSecretParamsFileKey = Prefix + "SECRETS__SERVERSECRETPARAMSFILE";

    internal const string BlobRootKey = Prefix + "BLOBROOT";
    internal const string MigrationPolicyKey = Prefix + "MIGRATIONPOLICY";
    internal const string RegistrationStrategyKey = Prefix + "REGISTRATIONSTRATEGY";
    internal const string FeaturesKey = Prefix + "FEATURES";

    internal const string PolicyMaxMailboxesKey = Prefix + "POLICY__MAXMAILBOXES";
    internal const string PolicyMaxMailboxBytesKey = Prefix + "POLICY__MAXMAILBOXBYTES";
    internal const string PolicyEnvelopeTtlKey = Prefix + "POLICY__ENVELOPETTL";
    internal const string PolicyMaxPendingRegistrationsKey = Prefix + "POLICY__MAXPENDINGREGISTRATIONS";
    internal const string PolicyPendingRegistrationTtlKey = Prefix + "POLICY__PENDINGREGISTRATIONTTL";

    internal const string RateLimitMaxRequestsPerMinuteKey = Prefix + "RATELIMIT__MAXREQUESTSPERMINUTE";
    internal const string RateLimitWindowKey = Prefix + "RATELIMIT__WINDOW";

    internal const string LimitsMaxConcurrentConnectionsKey = Prefix + "LIMITS__MAXCONCURRENTCONNECTIONS";
    internal const string LimitsMaxStreamsPerConnectionKey = Prefix + "LIMITS__MAXSTREAMSPERCONNECTION";
    internal const string LimitsInitialConnectionWindowSizeKey = Prefix + "LIMITS__INITIALCONNECTIONWINDOWSIZE";
    internal const string LimitsInitialStreamWindowSizeKey = Prefix + "LIMITS__INITIALSTREAMWINDOWSIZE";
    internal const string LimitsKeepAlivePingDelayKey = Prefix + "LIMITS__KEEPALIVEPINGDELAY";
    internal const string LimitsKeepAlivePingTimeoutKey = Prefix + "LIMITS__KEEPALIVEPINGTIMEOUT";
    internal const string LimitsMaxReceiveMessageSizeKey = Prefix + "LIMITS__MAXRECEIVEMESSAGESIZE";
    internal const string LimitsRequestHeadersTimeoutKey = Prefix + "LIMITS__REQUESTHEADERSTIMEOUT";
    internal const string LimitsKeepAliveTimeoutKey = Prefix + "LIMITS__KEEPALIVETIMEOUT";
    internal const string LimitsMaxRequestHeaderCountKey = Prefix + "LIMITS__MAXREQUESTHEADERCOUNT";
    internal const string LimitsMaxRequestHeadersTotalSizeKey = Prefix + "LIMITS__MAXREQUESTHEADERSTOTALSIZE";
    internal const string LimitsTlsHandshakeTimeoutKey = Prefix + "LIMITS__TLSHANDSHAKETIMEOUT";

    internal const string BlobMaxQuotaBytesKey = Prefix + "BLOBS__MAXQUOTABYTES";
    internal const string BlobTtlKey = Prefix + "BLOBS__TTL";

    private const string DefaultBindAddress = "0.0.0.0";
    private const int DefaultStunPort = 3478;
    private const long DefaultBlobQuotaBytes = 5L * 1024 * 1024 * 1024;
    private static readonly TimeSpan DefaultBlobTtl = TimeSpan.FromDays(30);
    private static readonly TimeSpan DefaultRateLimitWindow = TimeSpan.FromMinutes(1);

    public static DomainResult<ServeBundle> Bind(IEnvVarSource env, SecretFileReader secrets)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(secrets);

        var postgres = PostgresEnvBinder.Bind(env, secrets);
        if (postgres.IsFailure)
        {
            return Fail(postgres.Error);
        }

        // gRPC serving endpoint — an explicit, non-ephemeral port is required.
        var transportPort = EnvParsing.Required(env, TransportPortKey);
        if (transportPort.IsFailure)
        {
            return Fail(transportPort.Error);
        }

        var bindAddress = EnvParsing.Optional(env, TransportBindAddressKey) ?? DefaultBindAddress;
        var endpoint = ServeBindEndpoint.Parse(bindAddress, transportPort.Value);
        if (endpoint.IsFailure)
        {
            return Fail(endpoint.Error);
        }

        // STUN responder — standard port by default; shares the transport bind
        // address (loopback-only STUN is useless on a container host).
        var stunPort = EnvParsing.OptionalPort(env, StunPortKey, DefaultStunPort);
        if (stunPort.IsFailure)
        {
            return Fail(stunPort.Error);
        }

        var stun = new UdpStunResponderOptions
        {
            Port = stunPort.Value,
            BindAddress = endpoint.Value.Address,
        };

        // Deployment-mounted root secrets: path checks only (see class remarks).
        var signingPrivateKey = BindSecretPath(env, secrets, SigningPrivateKeyFileKey);
        if (signingPrivateKey.IsFailure)
        {
            return Fail(signingPrivateKey.Error);
        }

        var signingPublicKey = BindSecretPath(env, secrets, SigningPublicKeyFileKey);
        if (signingPublicKey.IsFailure)
        {
            return Fail(signingPublicKey.Error);
        }

        var serverSecretParams = BindSecretPath(env, secrets, ServerSecretParamsFileKey);
        if (serverSecretParams.IsFailure)
        {
            return Fail(serverSecretParams.Error);
        }

        var secretOptions = new RelaySecretsOptions
        {
            SigningPrivateKeyFile = signingPrivateKey.Value.Path,
            SigningPublicKeyFile = signingPublicKey.Value.Path,
            ServerSecretParamsFile = serverSecretParams.Value.Path,
        };

        // Optional identity pin. When pinned, ExpectedRelayIdentityId is set too
        // so the options-level gate and the startup VerifyRelayIdentity step
        // enforce the same semantic (§2.2, §3.4).
        RelayIdentityPin pin = new RelayIdentityPin.Unpinned();
        if (EnvParsing.Optional(env, EnvParsing.RelayIdentityIdKey) is { } rawIdentity)
        {
            var identity = EnvParsing.ParsePublicIdentityId(EnvParsing.RelayIdentityIdKey, rawIdentity);
            if (identity.IsFailure)
            {
                return Fail(identity.Error);
            }

            pin = new RelayIdentityPin.Pinned(identity.Value);
            secretOptions.ExpectedRelayIdentityId = identity.Value;
        }

        var strategy = EnvParsing.OptionalEnum(env, RegistrationStrategyKey, RelayRegistrationStrategy.ApprovalRequired);
        if (strategy.IsFailure)
        {
            return Fail(strategy.Error);
        }

        var features = EnvParsing.OptionalFeatures(env, FeaturesKey, RelayFeatureFlags.All);
        if (features.IsFailure)
        {
            return Fail(features.Error);
        }

        var maxMailboxes = EnvParsing.OptionalPositiveInt(env, PolicyMaxMailboxesKey, RelayHostingPolicy.DefaultMaxMailboxes);
        if (maxMailboxes.IsFailure)
        {
            return Fail(maxMailboxes.Error);
        }

        var maxMailboxBytes = EnvParsing.OptionalPositiveLong(env, PolicyMaxMailboxBytesKey, RelayHostingPolicy.DefaultMaxMailboxBytes);
        if (maxMailboxBytes.IsFailure)
        {
            return Fail(maxMailboxBytes.Error);
        }

        var envelopeTtl = EnvParsing.OptionalSeconds(env, PolicyEnvelopeTtlKey, RelayHostingPolicy.DefaultEnvelopeTtl);
        if (envelopeTtl.IsFailure)
        {
            return Fail(envelopeTtl.Error);
        }

        var maxPending = EnvParsing.OptionalPositiveInt(env, PolicyMaxPendingRegistrationsKey, RelayHostingPolicy.DefaultMaxPendingRegistrations);
        if (maxPending.IsFailure)
        {
            return Fail(maxPending.Error);
        }

        var pendingTtl = EnvParsing.OptionalSeconds(env, PolicyPendingRegistrationTtlKey, RelayHostingPolicy.DefaultPendingRegistrationTtl);
        if (pendingTtl.IsFailure)
        {
            return Fail(pendingTtl.Error);
        }

        // AutoApproveLocalhost is pinned false (§3.4) — never an env toggle.
        var hostingPolicy = new RelayHostingPolicy(
            registrationStrategy: strategy.Value,
            autoApproveLocalhost: false,
            enabledFeatures: features.Value,
            maxMailboxes: maxMailboxes.Value,
            maxMailboxBytes: maxMailboxBytes.Value,
            envelopeTtl: envelopeTtl.Value,
            maxPendingRegistrations: maxPending.Value,
            pendingRegistrationTtl: pendingTtl.Value);

        var maxRequestsPerMinute = EnvParsing.OptionalPositiveInt(env, RateLimitMaxRequestsPerMinuteKey, 120);
        if (maxRequestsPerMinute.IsFailure)
        {
            return Fail(maxRequestsPerMinute.Error);
        }

        var rateLimitWindow = EnvParsing.OptionalSeconds(env, RateLimitWindowKey, DefaultRateLimitWindow);
        if (rateLimitWindow.IsFailure)
        {
            return Fail(rateLimitWindow.Error);
        }

        var rateLimit = new AuthenticatedMemberRateLimiterOptions
        {
            MaxRequestsPerMinute = maxRequestsPerMinute.Value,
            Window = rateLimitWindow.Value,
        };

        // H-1 transport bounds — every field optional; an unset bound resolves to
        // the relay's documented default inside TransportLimits (unpacked at T3A),
        // so a public relay is never left unbounded by omission.
        var maxConcurrentConnections = EnvParsing.OptionalNullablePositiveInt(env, LimitsMaxConcurrentConnectionsKey);
        if (maxConcurrentConnections.IsFailure)
        {
            return Fail(maxConcurrentConnections.Error);
        }

        var maxStreamsPerConnection = EnvParsing.OptionalNullablePositiveInt(env, LimitsMaxStreamsPerConnectionKey);
        if (maxStreamsPerConnection.IsFailure)
        {
            return Fail(maxStreamsPerConnection.Error);
        }

        var initialConnectionWindowSize = EnvParsing.OptionalNullablePositiveInt(env, LimitsInitialConnectionWindowSizeKey);
        if (initialConnectionWindowSize.IsFailure)
        {
            return Fail(initialConnectionWindowSize.Error);
        }

        var initialStreamWindowSize = EnvParsing.OptionalNullablePositiveInt(env, LimitsInitialStreamWindowSizeKey);
        if (initialStreamWindowSize.IsFailure)
        {
            return Fail(initialStreamWindowSize.Error);
        }

        var maxReceiveMessageSize = EnvParsing.OptionalNullablePositiveInt(env, LimitsMaxReceiveMessageSizeKey);
        if (maxReceiveMessageSize.IsFailure)
        {
            return Fail(maxReceiveMessageSize.Error);
        }

        var keepAlivePingDelay = EnvParsing.OptionalNullableSeconds(env, LimitsKeepAlivePingDelayKey);
        if (keepAlivePingDelay.IsFailure)
        {
            return Fail(keepAlivePingDelay.Error);
        }

        var keepAlivePingTimeout = EnvParsing.OptionalNullableSeconds(env, LimitsKeepAlivePingTimeoutKey);
        if (keepAlivePingTimeout.IsFailure)
        {
            return Fail(keepAlivePingTimeout.Error);
        }

        var requestHeadersTimeout = EnvParsing.OptionalNullableSeconds(env, LimitsRequestHeadersTimeoutKey);
        if (requestHeadersTimeout.IsFailure)
        {
            return Fail(requestHeadersTimeout.Error);
        }

        var keepAliveTimeout = EnvParsing.OptionalNullableSeconds(env, LimitsKeepAliveTimeoutKey);
        if (keepAliveTimeout.IsFailure)
        {
            return Fail(keepAliveTimeout.Error);
        }

        var maxRequestHeaderCount = EnvParsing.OptionalNullablePositiveInt(env, LimitsMaxRequestHeaderCountKey);
        if (maxRequestHeaderCount.IsFailure)
        {
            return Fail(maxRequestHeaderCount.Error);
        }

        var maxRequestHeadersTotalSize = EnvParsing.OptionalNullablePositiveInt(env, LimitsMaxRequestHeadersTotalSizeKey);
        if (maxRequestHeadersTotalSize.IsFailure)
        {
            return Fail(maxRequestHeadersTotalSize.Error);
        }

        var tlsHandshakeTimeout = EnvParsing.OptionalNullableSeconds(env, LimitsTlsHandshakeTimeoutKey);
        if (tlsHandshakeTimeout.IsFailure)
        {
            return Fail(tlsHandshakeTimeout.Error);
        }

        var transportLimits = TransportLimits.Create(
            maxConcurrentConnections: maxConcurrentConnections.Value,
            maxStreamsPerConnection: maxStreamsPerConnection.Value,
            initialConnectionWindowSize: initialConnectionWindowSize.Value,
            initialStreamWindowSize: initialStreamWindowSize.Value,
            maxReceiveMessageSize: maxReceiveMessageSize.Value,
            keepAlivePingDelay: keepAlivePingDelay.Value,
            keepAlivePingTimeout: keepAlivePingTimeout.Value,
            requestHeadersTimeout: requestHeadersTimeout.Value,
            keepAliveTimeout: keepAliveTimeout.Value,
            maxRequestHeaderCount: maxRequestHeaderCount.Value,
            maxRequestHeadersTotalSize: maxRequestHeadersTotalSize.Value,
            tlsHandshakeTimeout: tlsHandshakeTimeout.Value);
        if (transportLimits.IsFailure)
        {
            return Fail(transportLimits.Error);
        }

        var blobRootRaw = EnvParsing.Required(env, BlobRootKey);
        if (blobRootRaw.IsFailure)
        {
            return Fail(blobRootRaw.Error);
        }

        var blobRoot = WritableDirectoryPath.Create(blobRootRaw.Value);
        if (blobRoot.IsFailure)
        {
            return Fail(blobRoot.Error);
        }

        // EnsureCreated — the only permitted adapter side effect (§2.1).
        try
        {
            Directory.CreateDirectory(blobRoot.Value.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                $"{BlobRootKey} directory cannot be created: {ex.Message}"));
        }

        var blobQuota = EnvParsing.OptionalPositiveLong(env, BlobMaxQuotaBytesKey, DefaultBlobQuotaBytes);
        if (blobQuota.IsFailure)
        {
            return Fail(blobQuota.Error);
        }

        var blobTtl = EnvParsing.OptionalSeconds(env, BlobTtlKey, DefaultBlobTtl);
        if (blobTtl.IsFailure)
        {
            return Fail(blobTtl.Error);
        }

        var migrationPolicy = EnvParsing.OptionalEnum(env, MigrationPolicyKey, StartupMigrationPolicy.ApplyMigrations);
        if (migrationPolicy.IsFailure)
        {
            return Fail(migrationPolicy.Error);
        }

        return DomainResult<ServeBundle>.Success(new ServeBundle(
            Postgres: postgres.Value,
            BindEndpoint: endpoint.Value,
            Stun: stun,
            Secrets: secretOptions,
            IdentityPin: pin,
            HostingPolicy: hostingPolicy,
            RateLimit: rateLimit,
            TransportLimits: transportLimits.Value,
            BlobRoot: blobRoot.Value,
            BlobLimits: new BlobStoreLimits(blobQuota.Value, blobTtl.Value),
            MigrationPolicy: migrationPolicy.Value));
    }

    /// <summary>Required mounted path → syntactic VO → existence/readability/mode gate.</summary>
    private static DomainResult<MountedFilePath> BindSecretPath(
        IEnvVarSource env,
        SecretFileReader secrets,
        string key)
    {
        var raw = EnvParsing.Required(env, key);
        if (raw.IsFailure)
        {
            return DomainResult<MountedFilePath>.Failure(raw.Error);
        }

        var path = MountedFilePath.Create(raw.Value);
        if (path.IsFailure)
        {
            return path;
        }

        var verify = secrets.VerifySecretFile(path.Value);
        return verify.IsFailure
            ? DomainResult<MountedFilePath>.Failure(verify.Error)
            : path;
    }

    private static DomainResult<ServeBundle> Fail(DomainError error) =>
        DomainResult<ServeBundle>.Failure(error);
}
