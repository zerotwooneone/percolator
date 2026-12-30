namespace Percolator.Relay.Composition;

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Percolator.Application.Hosting;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Events;
using Percolator.Infrastructure.Maintenance;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.Infrastructure.Postgres.DependencyInjection;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Transport;
using Percolator.PluginSdk.Events;
using Percolator.Relay.Adapters.Environment;
using Percolator.Relay.Adapters.Secrets;
using Percolator.Relay.Adapters.Hosting;
using Percolator.Relay.Application.Serve;
using Percolator.Relay.Domain;

/// <summary>
/// The <c>serve</c> composition root (§2.6): consumes the Phase-1-bound
/// <see cref="ServeBundle"/>, registers the full serve slice on the supplied
/// <see cref="HostApplicationBuilder"/>, builds the Generic Host that runs the
/// pruner <see cref="IHostedService"/>s, and populates the ordered
/// <see cref="IRelayLifecycleStep"/> list the <see cref="RelayStartupWorkflow"/>
/// executes. No socket binds and no database contact happen here — binding and
/// migration are lifecycle-step concerns.
/// <para>
/// The canonical relay identity is derived from the mounted signing public key
/// at composition time (§1.1 #4) — never from config — and feeds both
/// <c>AddPercolatorRelayServer</c> and <see cref="ResolveRelayIdentityStep"/>'s
/// expected-identity parameter. <c>IngressFilterService</c> is deliberately
/// absent: it serves client-side ingress, which no relay endpoint consumes (§2.6).
/// </para>
/// </summary>
internal static class ServeComposition
{
    /// <summary>Ed25519 signing key length — mirrors RelaySecretsOptions.Ed25519KeyLength (internal there).</summary>
    private const int SigningKeyLength = 32;

    /// <summary>Aggregate ops-summary cadence (§3.8 H-6).</summary>
    private static readonly TimeSpan OpsSummaryInterval = TimeSpan.FromSeconds(60);

    public static IHost Compose(HostApplicationBuilder builder, ServeBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(bundle);

        var services = builder.Services;

        // Derived from the live signing public key material — the only identity
        // the secrets providers can prove. When ServeBundle.IdentityPin is Pinned,
        // RelaySecretsOptions.Validate() (inside AddConfigFileRelaySecrets) has
        // already enforced pin == derived identity.
        var relayIdentityId = DeriveRelayIdentity(bundle.Secrets);

        // §3.6 framework log clamp on the outer host; the inner Kestrel
        // WebApplication self-clamps inside KestrelPeerTransportServer.StartAsync.
        builder.Logging.AddPrivacyClampedLogging();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddSingleton<ITransportCertificateProvider>(
            _ => new InMemoryTransportCertificateProvider(includeNetworkInterfaceSans: false));
        services.AddSingleton<IRelayHostingPolicyProvider>(
            new RelayHostingPolicyHolder(bundle.HostingPolicy));

        // Concrete registrations first so the ops-snapshot provider observes the
        // same instances the endpoints use — the interface aliases below, and
        // AddPercolatorRelayServer's TryAddSingleton for the broker, then yield
        // to them (same trick as TestRelayServer).
        services.AddSingleton(bundle.RateLimit);
        services.AddSingleton<InMemoryAuthenticatedMemberRateLimiter>();
        services.AddSingleton<IAuthenticatedMemberRateLimiter>(
            sp => sp.GetRequiredService<InMemoryAuthenticatedMemberRateLimiter>());
        services.AddSingleton<InMemoryMailboxNotificationBroker>();
        services.AddSingleton<IMailboxNotificationBroker>(
            sp => sp.GetRequiredService<InMemoryMailboxNotificationBroker>());

        services.AddSingleton(new CryptographyOptions());
        services.AddSingleton<ICryptoEngine, SignalCryptoEngine>();
        services.AddScoped<RelayAciProofOfPossessionService>();
        services.AddScoped<IExchangeRegistrationModerationService, ExchangeRegistrationModerationService>();

        // Bounded blind blob store + shared root initializer + retention pruner
        // (§3.6). AddBlobStorageInfrastructure is deliberately not used — it
        // pulls client-only ports (§5.1).
        services.AddSingleton<ILocalChunkStore>(new LocalFileChunkStore(
            storageDirectory: bundle.BlobRoot.Path,
            maxCacheQuotaBytes: bundle.BlobLimits.MaxQuotaBytes));
        // Upload staging lives inside the blob root volume — the container's
        // only designated writable mount besides /tmp.
        services.AddSingleton(new BlobStagingOptions(bundle.BlobRoot.Path));
        services.AddSingleton<IBlobRootInitializer>(
            new FileSystemBlobRootInitializer(bundle.BlobRoot.Path));
        services.AddHostedService(_ => new RelayBlobRetentionPruner(
            storageDirectory: bundle.BlobRoot.Path,
            maxCacheQuotaBytes: bundle.BlobLimits.MaxQuotaBytes,
            blobTtl: bundle.BlobLimits.Ttl));

        // Pending-registration TTL prune — expires unreviewed PendingApproval
        // rows while preserving latched Approved/Rejected/Blocked decisions.
        services.AddHostedService(sp => new RelayPendingRegistrationPruner(
            sp.GetRequiredService<IPendingMailboxRegistrationRepository>(),
            sp.GetRequiredService<IEventPublisher>(),
            TimeProvider.System,
            sp.GetRequiredService<ILogger<RelayPendingRegistrationPruner>>(),
            relayIdentityId,
            bundle.HostingPolicy.PendingRegistrationTtl));

        // One InMemoryEventBus backs all three plugin event ports (§2.6).
        services.AddSingleton<InMemoryEventBus>();
        services.AddSingleton<IEventBus>(sp => sp.GetRequiredService<InMemoryEventBus>());
        services.AddSingleton<IEventPublisher>(sp => sp.GetRequiredService<InMemoryEventBus>());
        services.AddSingleton<IEventSubscriber>(sp => sp.GetRequiredService<InMemoryEventBus>());

        services.AddPercolatorRelayServer(relayIdentityId);
        services.AddPercolatorRelayPostgresPersistence(bundle.Postgres);
        services.AddConfigFileRelaySecrets(bundle.Secrets);

        // The shared ResolveRelayIdentityStep consumes the framework-agnostic
        // IServerSecretParamsProvider port; bridge it over the Infrastructure
        // IRelayServerSecretParamsProvider that AddConfigFileRelaySecrets
        // registers (identical contract — ports differ only by assembly layer).
        services.AddSingleton<IServerSecretParamsProvider>(sp =>
            new ServerSecretParamsProviderAdapter(sp.GetRequiredService<IRelayServerSecretParamsProvider>()));

        // STUN responder — driven via IStunResponderPort; no IHostedService
        // facade. The UdpStunResponderService itself also self-gates on the
        // SwarmTracker feature flag at StartAsync.
        services.AddSingleton(bundle.Stun);
        services.AddSingleton<UdpStunResponderService>();
        services.AddSingleton<IUdpStunEndpointProvider>(sp => sp.GetRequiredService<UdpStunResponderService>());
        services.AddSingleton<IStunResponderPort>(sp =>
            new StunResponderAdapter(sp.GetRequiredService<UdpStunResponderService>()));

        // gRPC transport — driven explicitly via IPeerTransportServer.StartAsync
        // from StartTransportStep; no IHostedService facade (§5.1). The
        // TransportLimits VO is unpacked onto PeerTransportServerOptions here —
        // the single point where env-bound limits meet the transport options (§6 T3A).
        var transportOptions = new PeerTransportServerOptions
        {
            BindAddress = bundle.BindEndpoint.Address,
        };
        ApplyTransportLimits(transportOptions, bundle.TransportLimits);
        services.AddSingleton(transportOptions);
        services.AddSingleton(sp => new KestrelPeerTransportServer(
            sp.GetRequiredService<ITransportCertificateProvider>(),
            sp,
            sp.GetRequiredService<PeerTransportServerOptions>(),
            sp.GetService<ILogger<KestrelPeerTransportServer>>()));
        services.AddSingleton<IPeerTransportServer>(sp => sp.GetRequiredService<KestrelPeerTransportServer>());

        // Aggregate-only ops telemetry (§3.8 H-6) — the host's sole observability
        // surface. Only counters with a real in-memory source are emitted.
        services.AddSingleton<IRelayOpsSnapshot>(sp => new RelayOpsSnapshotProvider(
            sp.GetRequiredService<InMemoryTransferPipeBroker>(),
            sp.GetRequiredService<InMemorySwarmTrackerRegistry>(),
            sp.GetRequiredService<InMemoryMailboxNotificationBroker>(),
            sp.GetRequiredService<InMemoryAuthenticatedMemberRateLimiter>()));
        services.AddHostedService(sp => new RelayOpsSummaryLogger(
            sp.GetRequiredService<IRelayOpsSnapshot>(),
            TimeProvider.System,
            sp.GetRequiredService<ILogger<RelayOpsSummaryLogger>>(),
            OpsSummaryInterval));

        // Lifecycle surface: the ordered step list is registered as a mutable
        // List<> surfaced read-only — it is populated after Build() so steps can
        // wrap the built IHost (GenericHostLifetimeAdapter) and resolve real
        // collaborators from the provider. Program resolves the workflows and
        // context from host.Services.
        var steps = new List<IRelayLifecycleStep>(capacity: 6);
        services.AddSingleton<IReadOnlyList<IRelayLifecycleStep>>(steps);
        services.AddSingleton<RelayLifecycleContext>();
        services.AddSingleton<RelayStartupWorkflow>();
        services.AddSingleton<RelayShutdownWorkflow>();

        var host = builder.Build();
        PopulateStepList(host, steps, bundle, relayIdentityId);
        return host;
    }

    /// <summary>
    /// Ordered per §2.2/§2.6: blob-root init → migrations (policy-gated) → hosted
    /// pruners → fail-closed identity → STUN (feature-gated) → transport. Steps
    /// are constructed eagerly against the built provider — a missing
    /// registration fails at composition, not mid-boot.
    /// </summary>
    private static void PopulateStepList(
        IHost host,
        List<IRelayLifecycleStep> steps,
        ServeBundle bundle,
        PublicIdentityId relayIdentityId)
    {
        var services = host.Services;

        // Blob-root init runs first: the directory sweep (.percolator-part
        // orphans) precedes any component that could serve blob traffic (§3.6).
        steps.Add(new InitializeBlobRootStep(services.GetRequiredService<IBlobRootInitializer>()));

        // StartupMigrationPolicy gates *inclusion* — the shared step itself
        // never sees the policy (§2.2 cross-assembly rule).
        if (bundle.MigrationPolicy == StartupMigrationPolicy.ApplyMigrations)
        {
            steps.Add(new ApplyMigrationsStep(services.GetRequiredService<IRelayDatabaseMigrator>()));
        }

        steps.Add(new StartHostedServicesStep(new GenericHostLifetimeAdapter(host)));

        // expectedIdentityId is the composition-derived identity (== the
        // ExpectedRelayIdentityId pin whenever one is bound — enforced by
        // RelaySecretsOptions.Validate). VerifyRelayIdentity re-derives it from
        // live key material at startup, fail-closed.
        steps.Add(new ResolveRelayIdentityStep(
            services.GetRequiredService<IRelaySigningKeyProvider>(),
            services.GetRequiredService<IServerSecretParamsProvider>(),
            relayIdentityId,
            bundle.IdentityPin));

        // STUN is a RelayFeatureFlags.SwarmTracker gate — no separate toggle (§5.4).
        if (bundle.HostingPolicy.IsFeatureEnabled(RelayFeatureFlags.SwarmTracker))
        {
            steps.Add(new StartStunResponderStep(services.GetRequiredService<IStunResponderPort>()));
        }

        steps.Add(new StartTransportStep(
            services.GetRequiredService<IPeerTransportServer>(),
            bundle.BindEndpoint.Address,
            bundle.BindEndpoint.Port));
    }

    /// <summary>
    /// The §3.8 H-1 single unpack point: applies the relay-local
    /// <see cref="TransportLimits"/> VO onto <see cref="PeerTransportServerOptions"/>.
    /// Null bounds leave the conservative option defaults in place.
    /// </summary>
    private static void ApplyTransportLimits(PeerTransportServerOptions options, TransportLimits limits)
    {
        if (limits.MaxConcurrentConnections is { } maxConnections)
        {
            options.MaxConcurrentConnections = maxConnections;
        }

        if (limits.MaxStreamsPerConnection is { } maxStreams)
        {
            options.Http2.MaxStreamsPerConnection = maxStreams;
        }

        if (limits.InitialConnectionWindowSize is { } connectionWindow)
        {
            options.Http2.InitialConnectionWindowSize = connectionWindow;
        }

        if (limits.InitialStreamWindowSize is { } streamWindow)
        {
            options.Http2.InitialStreamWindowSize = streamWindow;
        }

        if (limits.KeepAlivePingDelay is { } pingDelay)
        {
            options.Http2.KeepAlivePingDelay = pingDelay;
        }

        if (limits.KeepAlivePingTimeout is { } pingTimeout)
        {
            options.Http2.KeepAlivePingTimeout = pingTimeout;
        }

        if (limits.MaxReceiveMessageSize is { } maxMessageSize)
        {
            options.MaxReceiveMessageSize = maxMessageSize;
        }

        if (limits.RequestHeadersTimeout is { } requestHeadersTimeout)
        {
            options.RequestHeadersTimeout = requestHeadersTimeout;
        }

        if (limits.KeepAliveTimeout is { } keepAliveTimeout)
        {
            options.KeepAliveTimeout = keepAliveTimeout;
        }

        if (limits.MaxRequestHeaderCount is { } maxRequestHeaderCount)
        {
            options.MaxRequestHeaderCount = maxRequestHeaderCount;
        }

        if (limits.MaxRequestHeadersTotalSize is { } maxRequestHeadersTotalSize)
        {
            options.MaxRequestHeadersTotalSize = maxRequestHeadersTotalSize;
        }
    }

    /// <summary>
    /// Derives the canonical <see cref="PublicIdentityId"/> from the mounted
    /// signing public key — raw 32 bytes or UTF-8 base64, the same decode
    /// convention <see cref="RelaySecretsOptions"/> applies. Buffers are
    /// zeroized immediately; decode failures surface as
    /// <see cref="InvalidOperationException"/> so the entry point maps them to
    /// the secret-load exit code.
    /// </summary>
    private static PublicIdentityId DeriveRelayIdentity(RelaySecretsOptions secrets)
    {
        byte[] fileBytes;
        try
        {
            fileBytes = File.ReadAllBytes(secrets.SigningPublicKeyFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(
                $"Relay signing public key file '{secrets.SigningPublicKeyFile}' is missing or unreadable.", ex);
        }

        try
        {
            // Shared raw-or-base64 decode — the same convention the `identity`
            // verb and the `admin` public-key fallback apply.
            var keyBytes = RelayPublicKeyCodec.DecodeRawOrBase64Utf8(fileBytes);
            if (keyBytes is null)
            {
                throw new InvalidOperationException(
                    $"Relay signing public key file '{secrets.SigningPublicKeyFile}' is not a raw or base64 Ed25519 key.");
            }

            try
            {
                var identityKey = IdentityKey.FromSpan(keyBytes);
                return RelayRegistration.DeriveRelayIdentityId(identityKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(keyBytes);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileBytes);
        }
    }

    /// <summary>
    /// Thin relay-local step: runs the shared <see cref="IBlobRootInitializer"/>
    /// (directory ensure + <c>.percolator-part</c> orphan sweep) as the first
    /// lifecycle step. Pushes no handle — the initializer starts nothing that a
    /// teardown would stop; its <see cref="DomainResult"/> is returned verbatim.
    /// </summary>
    private sealed class InitializeBlobRootStep : IRelayLifecycleStep
    {
        private readonly IBlobRootInitializer _initializer;

        public InitializeBlobRootStep(IBlobRootInitializer initializer)
        {
            ArgumentNullException.ThrowIfNull(initializer);
            _initializer = initializer;
        }

        public string Name => "InitializeBlobRoot";

        public Task<DomainResult> ExecuteAsync(RelayLifecycleContext context, CancellationToken ct = default) =>
            _initializer.InitializeAsync(ct);
    }

    /// <summary>
    /// Bridges the Infrastructure <see cref="IRelayServerSecretParamsProvider"/>
    /// onto the Application-side <see cref="IServerSecretParamsProvider"/> port
    /// the shared <see cref="ResolveRelayIdentityStep"/> consumes — the contracts
    /// are identical; the ports differ only by assembly layer.
    /// </summary>
    private sealed class ServerSecretParamsProviderAdapter : IServerSecretParamsProvider
    {
        private readonly IRelayServerSecretParamsProvider _inner;

        public ServerSecretParamsProviderAdapter(IRelayServerSecretParamsProvider inner)
        {
            ArgumentNullException.ThrowIfNull(inner);
            _inner = inner;
        }

        public Task<ServerSecretParamsBytes> GetOrCreateAsync(
            PublicIdentityId relayIdentityId,
            CancellationToken ct = default) =>
            _inner.GetOrCreateAsync(relayIdentityId, ct);
    }
}
