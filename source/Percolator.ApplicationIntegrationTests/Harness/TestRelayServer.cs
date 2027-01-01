namespace Percolator.ApplicationIntegrationTests.Harness;

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Percolator.Application.Hosting;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Events;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.Infrastructure.Postgres;
using Percolator.Infrastructure.Postgres.DependencyInjection;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Endpoints;
using Percolator.Infrastructure.Maintenance;
using Percolator.PluginSdk.Events;
using Percolator.Relay.Adapters.Hosting;
using Percolator.Relay.Application.Serve;

public sealed class TestRelayServer : IAsyncDisposable
{
    // Shared process-wide allocator so concurrently-started harnesses never pick
    // the same canonical-range port.
    private static readonly PortReservationService PortAllocator = new();

    private readonly SqliteConnection? _keeperConnection;
    private readonly ServiceProvider _serviceProvider;
    private readonly KestrelPeerTransportServer _server;
    private readonly RelayHostingPolicyHolder _policyHolder;
    private readonly string _blobStorageDir;
    private readonly string? _secretsDir;
    private readonly RelayLifecycleContext _lifecycleContext;

    public PublicIdentityId RelayIdentityId { get; }
    public IdentityKey RelaySigningPublicKey { get; }
    public RelayEndpoint Endpoint { get; private set; } = null!;
    public RelayHostingPolicy Policy
    {
        get => _policyHolder.GetPolicy();
        set => _policyHolder.UpdatePolicy(value);
    }
    public IServiceProvider Services => _serviceProvider;

    private TestRelayServer(BootComposition boot, RelayLifecycleContext lifecycleContext)
    {
        _keeperConnection = boot.KeeperConnection;
        _serviceProvider = boot.Services;
        _server = boot.Transport;
        _policyHolder = boot.PolicyHolder;
        _blobStorageDir = boot.BlobStorageDirectory;
        _secretsDir = boot.SecretsDirectory;
        _lifecycleContext = lifecycleContext;
        RelayIdentityId = boot.RelayIdentityId;
        RelaySigningPublicKey = boot.RelaySigningPublicKey;
    }

    /// <summary>
    /// Starts a test relay by composing the shared <see cref="RelayStartupWorkflow"/>
    /// step list — the same production boot path the standalone relay host and the
    /// Desktop embedded exchange run: (migrations on Postgres) → identity resolution →
    /// STUN → transport. When <paramref name="postgresOptions"/> is supplied the relay's
    /// persistence runs on Postgres (<see cref="PostgresServiceCollectionExtensions.AddPercolatorRelayPostgresPersistence"/>);
    /// otherwise it uses the default in-memory Sqlite provider. Provider parity for
    /// integration suites is selected purely through this parameter (§5.5 Phase C).
    /// </summary>
    public static async Task<TestRelayServer> StartAsync(
        RelayHostingPolicy? initialPolicy = null,
        AuthenticatedMemberRateLimiterOptions? rateLimiterOptions = null,
        PostgresRelayStorageOptions? postgresOptions = null,
        PeerTransportServerOptions? transportOptions = null)
    {
        var boot = await ComposeAsync(
                initialPolicy,
                rateLimiterOptions,
                postgresOptions,
                identityPin: new RelayIdentityPin.Unpinned(),
                transportOptions)
            .ConfigureAwait(false);

        var context = new RelayLifecycleContext();
        var startup = await new RelayStartupWorkflow(
                boot.Steps,
                boot.Services.GetService<ILogger<RelayStartupWorkflow>>() ?? NullLogger<RelayStartupWorkflow>.Instance)
            .RunAsync(context)
            .ConfigureAwait(false);

        if (startup.IsFailure)
        {
            var error = startup.Error;
            await boot.DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException(
                $"TestRelayServer failed to boot through {nameof(RelayStartupWorkflow)} ({error.Code}): {error.Description}");
        }

        return new TestRelayServer(boot, context)
        {
            Endpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", boot.Transport.BoundPort!.Value.Value)
        };
    }

    /// <summary>
    /// Test-side composition seam (T3B): builds the exact service provider, ordered
    /// lifecycle step list, transport server, and STUN port that <see cref="StartAsync"/>
    /// feeds to <see cref="RelayStartupWorkflow"/>, without running the workflow.
    /// Lifecycle tests drive the real workflow over this composition directly so
    /// failure modes can assert <see cref="DomainResult"/> error codes and
    /// never-bound socket state.
    /// </summary>
    internal static async Task<BootComposition> ComposeAsync(
        RelayHostingPolicy? initialPolicy,
        AuthenticatedMemberRateLimiterOptions? rateLimiterOptions,
        PostgresRelayStorageOptions? postgresOptions,
        RelayIdentityPin identityPin,
        PeerTransportServerOptions? transportOptions = null)
    {
        ArgumentNullException.ThrowIfNull(identityPin);

        // Endpoint member-bucket limiters are process-wide singletons, so harness
        // personas drain their real budgets across multi-transfer scenarios — widen
        // them the same way the pre-auth ingress budget is widened below: the
        // scenarios exercise product logic, not abuse bounds meant for internet sources.
        var harnessPolicy = RelayHostingPolicy.Default with
        {
            UploadFormIssuanceBurst = 100_000,
            TransferCredentialIssuanceBurst = 100_000,
            PreKeyFetchBurst = 100_000,
            // The harness registers every service unconditionally — the policy
            // must advertise the same surface so feature gates (e.g. the STUN
            // step's SwarmTracker check) see an enabled relay.
            EnabledFeatures = RelayFeatureFlags.All,
        };

        SqliteConnection? keeperConnection = null;
        string? sqliteConnectionString = null;
        string? secretsDirectory = null;
        if (postgresOptions is null)
        {
            SQLitePCL.Batteries_V2.Init();

            sqliteConnectionString = $"DataSource=file:relay_{Guid.NewGuid():N}?mode=memory&cache=shared";
            keeperConnection = new SqliteConnection(sqliteConnectionString);
            await keeperConnection.OpenAsync().ConfigureAwait(false);

            var dbOptions = new DbContextOptionsBuilder<PercolatorDbContext>()
                .UseSqlite(sqliteConnectionString)
                .Options;

            await using (var initDb = new PercolatorDbContext(dbOptions))
            {
                // Sqlite has no IRelayDatabaseMigrator implementation — schema creation
                // happens here at composition; the Sqlite step list omits ApplyMigrationsStep
                // (§2.2: SkipMigrations is expressed by omitting the step).
                await initDb.Database.EnsureCreatedAsync().ConfigureAwait(false);
            }
        }
        var policyHolder = new RelayHostingPolicyHolder(initialPolicy ?? harnessPolicy);
        var blobDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Percolator",
            "TestRelayBlobs",
            Guid.NewGuid().ToString("N"));

        // Generate the relay's root secret material up front so the canonical
        // RelayIdentityId is derived from it (matching DeriveRelayIdentityId).
        var material = RelayKeyMaterialGenerator.Generate();
        var relayPub = IdentityKey.FromSpan(material.SigningPublicKey);
        var relayIdentityId = RelayRegistration.DeriveRelayIdentityId(relayPub);
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddSingleton<ITransportCertificateProvider, InMemoryTransportCertificateProvider>();
        services.AddSingleton<IRelayHostingPolicyProvider>(policyHolder);

        if (postgresOptions is null)
        {
            services.AddDbContextFactory<PercolatorDbContext>(b => b.UseSqlite(sqliteConnectionString));
            services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<PercolatorDbContext>>().CreateDbContext());

            services.AddSingleton<IRelayMailboxCapabilityStore, SqliteRelayMailboxCapabilityStore>();
            services.AddScoped<IRelayPreKeyRepository>(sp => new SqliteRelayPreKeyRepository(sp.GetRequiredService<IDbContextFactory<PercolatorDbContext>>()));
            services.AddScoped<IRelayProfileRepository>(sp => new SqliteRelayProfileRepository(sp.GetRequiredService<IDbContextFactory<PercolatorDbContext>>()));
            services.AddScoped<IRelayLedgerRepository>(sp => new SqliteRelayLedgerRepository(sp.GetRequiredService<IDbContextFactory<PercolatorDbContext>>()));
            services.AddScoped<ILocalRelayAssociationRepository, SqliteLocalRelayAssociationRepository>();
            services.AddScoped<IPendingMailboxRegistrationRepository, SqlitePendingMailboxRegistrationRepository>();
            services.AddSingleton<IRelayServerSecretParamsProvider, SqliteRelayServerSecretParamsProvider>();
            services.AddSingleton<IRelayAciIdentityKeyPinRepository>(sp =>
                new SqliteRelayAciIdentityKeyPinRepository(sp.GetRequiredService<IDbContextFactory<PercolatorDbContext>>()));
        }
        else
        {
            services.AddPercolatorRelayPostgresPersistence(postgresOptions);
            // ServeComposition parity: a Postgres relay has zero
            // ILocalIdentityKeyStore (INV-PG-OPERATIONAL-SCHEMA-ONLY) — root
            // secrets come from the real file boundary via
            // AddConfigFileRelaySecrets (validates eagerly, registers
            // IRelaySigningKeyProvider + IRelayServerSecretParamsProvider).
            secretsDirectory = blobDir + "-secrets";
            Directory.CreateDirectory(secretsDirectory);
            var privateKeyFile = Path.Combine(secretsDirectory, "relay_signing_private_key");
            var publicKeyFile = Path.Combine(secretsDirectory, "relay_signing_public_key");
            var paramsFile = Path.Combine(secretsDirectory, "relay_server_secret_params");
            await File.WriteAllBytesAsync(privateKeyFile, material.SigningPrivateKey).ConfigureAwait(false);
            await File.WriteAllBytesAsync(publicKeyFile, material.SigningPublicKey).ConfigureAwait(false);
            await File.WriteAllBytesAsync(paramsFile, material.ServerSecretParams).ConfigureAwait(false);
            services.AddConfigFileRelaySecrets(new RelaySecretsOptions
            {
                SigningPrivateKeyFile = privateKeyFile,
                SigningPublicKeyFile = publicKeyFile,
                ServerSecretParamsFile = paramsFile,
                // ServeEnvBinder parity: the file-validation pin is set only when
                // the caller supplied one (RELAYIDENTITYID equivalent).
                ExpectedRelayIdentityId = identityPin is RelayIdentityPin.Pinned pinned
                    ? pinned.IdentityId
                    : null,
            });
        }

        // Shared lifecycle port for ResolveRelayIdentityStep: the engine's
        // IServerSecretParamsProvider surface is satisfied by the harness adapter
        // over whichever IRelayServerSecretParamsProvider the provider selected.
        services.AddSingleton<IServerSecretParamsProvider>(sp =>
            new ServerSecretParamsPortAdapter(sp.GetRequiredService<IRelayServerSecretParamsProvider>()));

        services.AddSingleton(rateLimiterOptions ?? new AuthenticatedMemberRateLimiterOptions());
        // Concretes first, interfaces forwarded — IRelayOpsSnapshot must observe
        // the same live instances the endpoints resolve (ServeComposition parity).
        services.AddSingleton<InMemoryAuthenticatedMemberRateLimiter>();
        services.AddSingleton<IAuthenticatedMemberRateLimiter>(
            sp => sp.GetRequiredService<InMemoryAuthenticatedMemberRateLimiter>());
        services.AddSingleton<InMemoryMailboxNotificationBroker>();
        services.AddSingleton<IMailboxNotificationBroker>(
            sp => sp.GetRequiredService<InMemoryMailboxNotificationBroker>());
        services.AddSingleton(new CryptographyOptions());
        services.AddSingleton<ICryptoEngine, SignalCryptoEngine>();
        services.AddSingleton<IGroupWireCodec, Percolator.Infrastructure.Serialization.ProtobufGroupWireCodec>();
        services.AddScoped<RelayAciProofOfPossessionService>();
        if (postgresOptions is null)
        {
            // Embedded/Desktop parity (Sqlite): in-memory identity store provides
            // both the local identity and the signing-key provider.
            var relayKeyStore = new InMemoryRelayIdentityKeyStore(
                relayIdentityId, EphemeralPrivateKey.FromSpan(material.SigningPrivateKey), relayPub);
            services.AddSingleton<ILocalIdentityKeyStore>(relayKeyStore);
            services.AddSingleton<IRelaySigningKeyProvider>(new LocalIdentityStoreRelaySigningKeyProvider(relayKeyStore));
        }
        services.AddSingleton(typeof(PublicIdentityId), relayIdentityId);

        // Both legs consumed the generator's buffer (key-store wrap or secret
        // file write) — it is done.
        CryptographicOperations.ZeroMemory(material.SigningPrivateKey);

        services.AddSingleton<InMemoryEventBus>();
        services.AddSingleton<IEventBus>(sp => sp.GetRequiredService<InMemoryEventBus>());
        services.AddSingleton<IEventPublisher>(sp => sp.GetRequiredService<InMemoryEventBus>());
        services.AddSingleton<IEventSubscriber>(sp => sp.GetRequiredService<InMemoryEventBus>());

        services.AddScoped<IExchangeRegistrationModerationService, ExchangeRegistrationModerationService>();
        services.AddSingleton<ILocalChunkStore>(new LocalFileChunkStore(blobDir));
        // Shared blob-root sweep: same .percolator-part orphan cleanup the relay host
        // and Desktop run at startup (IBlobRootInitializer is invoked during boot below).
        services.AddSingleton<IBlobRootInitializer>(new FileSystemBlobRootInitializer(blobDir));
        services.AddSingleton(new BlobStagingOptions(blobDir));

        // Every harness persona shares one loopback source address — grant a wide
        // ingress budget so multi-peer scenarios exercise product logic rather
        // than the per-IP flood bound meant for distinct internet sources.
        services.AddSingleton(new PreAuthRateLimiterOptions
        {
            IngressBurst = 100_000,
            IngressRefillPerMinute = 100_000,
            AuthFailureThreshold = 100_000
        });

        services.AddPercolatorRelayServer(relayIdentityId);

        // ServeComposition parity: hosted services run inside the boot list's
        // StartHostedServicesStep (HarnessLifetimePort below) — without them the
        // harness can never surface a hosted-service registration defect.
        services.AddHostedService(sp => new RelayPendingRegistrationPruner(
            sp.GetRequiredService<IPendingMailboxRegistrationRepository>(),
            sp.GetRequiredService<IEventPublisher>(),
            TimeProvider.System,
            sp.GetRequiredService<ILogger<RelayPendingRegistrationPruner>>(),
            relayIdentityId,
            policyHolder.GetPolicy().PendingRegistrationTtl));
        services.AddHostedService(_ => new RelayBlobRetentionPruner(
            storageDirectory: blobDir));

        // Aggregate-only ops telemetry — the host's sole observability surface
        // (ServeComposition parity); no RelayOpsSummaryLogger in tests.
        services.AddSingleton<IRelayOpsSnapshot>(sp => new RelayOpsSnapshotProvider(
            sp.GetRequiredService<InMemoryTransferPipeBroker>(),
            sp.GetRequiredService<InMemorySwarmTrackerRegistry>(),
            sp.GetRequiredService<InMemoryMailboxNotificationBroker>(),
            sp.GetRequiredService<InMemoryAuthenticatedMemberRateLimiter>()));

        services.AddSingleton(new UdpStunResponderOptions { BindAddress = IPAddress.Loopback, Port = 0 });
        services.AddSingleton<UdpStunResponderService>();
        services.AddSingleton<IUdpStunEndpointProvider>(sp => sp.GetRequiredService<UdpStunResponderService>());
        services.AddSingleton<IStunResponderPort>(sp =>
            new StunResponderAdapter(sp.GetRequiredService<UdpStunResponderService>()));

        var serviceProvider = services.BuildServiceProvider();

        var stunPort = serviceProvider.GetRequiredService<IStunResponderPort>();
        var certProvider = serviceProvider.GetRequiredService<ITransportCertificateProvider>();
        var server = new KestrelPeerTransportServer(
            certProvider, serviceProvider, transportOptions ?? new PeerTransportServerOptions());

        // The shared ordered step list (§2.2): Postgres includes ApplyMigrationsStep;
        // the Sqlite harness omits it (schema is EnsureCreated'd above). The harness
        // binds inside the canonical 5100–5199 range (DEC-CANONICAL-PORT-RANGE) —
        // RelayEndpoint strict validation rejects out-of-range ports, so ephemeral
        // OS-assigned binds are no longer representable.
        var steps = new List<IRelayLifecycleStep>();
        if (postgresOptions is not null)
        {
            steps.Add(new ApplyMigrationsStep(
                serviceProvider.GetRequiredService<IRelayDatabaseMigrator>()));
        }
        steps.Add(new StartHostedServicesStep(new HarnessLifetimePort(serviceProvider)));
        steps.Add(new ResolveRelayIdentityStep(
            serviceProvider.GetRequiredService<IRelaySigningKeyProvider>(),
            serviceProvider.GetRequiredService<IServerSecretParamsProvider>(),
            relayIdentityId,
            identityPin));
        if (policyHolder.GetPolicy().IsFeatureEnabled(RelayFeatureFlags.SwarmTracker))
        {
            steps.Add(new StartStunResponderStep(stunPort));
        }
        steps.Add(new StartTransportStep(
            server, IPAddress.Loopback, preferredPort: new PortNumber(PortAllocator.AllocateAvailablePort())));

        var boot = new BootComposition
        {
            KeeperConnection = keeperConnection,
            Services = serviceProvider,
            Transport = server,
            StunResponder = stunPort,
            PolicyHolder = policyHolder,
            BlobStorageDirectory = blobDir,
            SecretsDirectory = secretsDirectory,
            RelayIdentityId = relayIdentityId,
            RelaySigningPublicKey = relayPub,
            Steps = steps,
        };

        // The shared blob-root initializer runs as part of the boot sequence —
        // before the transport serves traffic — same posture as the relay host.
        var blobInit = await serviceProvider
            .GetRequiredService<IBlobRootInitializer>()
            .InitializeAsync()
            .ConfigureAwait(false);
        if (blobInit.IsFailure)
        {
            var error = blobInit.Error;
            await boot.DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException(
                $"TestRelayServer blob-root initialization failed ({error.Code}): {error.Description}");
        }

        return boot;
    }

    public IPEndPoint? StunEndpoint => _serviceProvider.GetRequiredService<IUdpStunEndpointProvider>().BoundEndpoint;
    public InMemorySwarmTrackerRegistry SwarmTrackerRegistry => _serviceProvider.GetRequiredService<InMemorySwarmTrackerRegistry>();
    public InMemoryTransferPipeBroker TransferPipeBroker => _serviceProvider.GetRequiredService<InMemoryTransferPipeBroker>();
    public string BlobStorageDirectory => _blobStorageDir;

    public RelayTransferCredential IssueTransferCredential()
    {
        var store = _serviceProvider.GetRequiredService<Percolator.Infrastructure.Transport.Relay.RelayEphemeralTokenStore>();
        var issued = store.IssueTransferCredential();
        if (issued.IsFailure)
        {
            throw new InvalidOperationException($"IssueTransferCredential failed: {issued.Error!.Description}");
        }
        return new RelayTransferCredential(Convert.ToBase64String(issued.Value.Token), issued.Value.ExpiresAtUtc);
    }

    public async Task StopAsync() => await _server.StopAsync().ConfigureAwait(false);

    public async Task RestartAsync()
    {
        await _server.StartAsync(IPAddress.Loopback, new PortNumber(Endpoint.Port!.Value)).ConfigureAwait(false);
    }

    public async Task<int> GetQueueDepthAsync(PublicIdentityId ownerId, DeviceId? deviceId = null)
    {
        var store = _serviceProvider.GetRequiredService<IRelayMailboxCapabilityStore>();
        var account = new RelayDeviceAccountId(ownerId, deviceId ?? DeviceId.Primary);
        var envelopes = await store.GetEnvelopesAsync(account).ConfigureAwait(false);
        return envelopes.Count;
    }

    public async Task<int> GetAvailableOneTimePreKeyCountAsync(PublicIdentityId ownerId)
    {
        var factory = _serviceProvider.GetService<IDbContextFactory<PercolatorDbContext>>();
        if (factory is null)
        {
            // Postgres path: no Sqlite context — answer through the port instead.
            var repo = _serviceProvider.GetRequiredService<IRelayPreKeyRepository>();
            var bundles = await repo.GetAllForAccountAsync(ownerId).ConfigureAwait(false);
            return bundles.Sum(b => b.AvailableOneTimePreKeyCount);
        }

        await using var db = await factory.CreateDbContextAsync().ConfigureAwait(false);
        var bytes = ownerId.ToByteArray();
        return await db.RelayOneTimePreKeys.CountAsync(k => k.OwnerRoutingToken == bytes).ConfigureAwait(false);
    }

    /// <summary>Sqlite-only entity probe — throws on the Postgres persistence path.</summary>
    public async Task<IReadOnlyList<RelayOneTimePreKeyEntity>> GetStoredOneTimePreKeysAsync(PublicIdentityId ownerId)
    {
        var factory = _serviceProvider.GetService<IDbContextFactory<PercolatorDbContext>>();
        if (factory is null)
        {
            throw new NotSupportedException(
                "GetStoredOneTimePreKeysAsync is a Sqlite-only probe; assert through IRelayPreKeyRepository on the Postgres path.");
        }

        await using var db = await factory.CreateDbContextAsync().ConfigureAwait(false);
        var bytes = ownerId.ToByteArray();
        return await db.RelayOneTimePreKeys.Where(k => k.OwnerRoutingToken == bytes).ToListAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Everything <see cref="ComposeAsync"/> builds for one test-relay boot: the
    /// service provider, the ordered lifecycle step list, and the transport/STUN
    /// components the workflow will start. Disposing an unbooted composition
    /// releases the provider, keeper connection, and blob directory.
    /// </summary>
    internal sealed class BootComposition : IAsyncDisposable
    {
        public required SqliteConnection? KeeperConnection { get; init; }
        public required ServiceProvider Services { get; init; }
        public required KestrelPeerTransportServer Transport { get; init; }
        public required IStunResponderPort StunResponder { get; init; }
        public required RelayHostingPolicyHolder PolicyHolder { get; init; }
        public required string BlobStorageDirectory { get; init; }
        public string? SecretsDirectory { get; init; }
        public required PublicIdentityId RelayIdentityId { get; init; }
        public required IdentityKey RelaySigningPublicKey { get; init; }
        public required IReadOnlyList<IRelayLifecycleStep> Steps { get; init; }

        public async ValueTask DisposeAsync()
        {
            await Transport.DisposeAsync().ConfigureAwait(false);
            await Services.DisposeAsync().ConfigureAwait(false);
            if (KeeperConnection is not null)
            {
                await KeeperConnection.DisposeAsync().ConfigureAwait(false);
            }

            foreach (var dir in new[] { BlobStorageDirectory, SecretsDirectory })
            {
                if (dir is not null && Directory.Exists(dir))
                {
                    try
                    {
                        Directory.Delete(dir, recursive: true);
                    }
                    catch
                    {
                        // Best-effort directory cleanup
                    }
                }
            }
        }
    }

    /// <summary>
    /// Minimal in-memory identity key store for the test relay using a real Ed25519/X25519 keypair
    /// so native sealed-sender server/sender certificates verify cleanly against <see cref="PublicKey"/>.
    /// </summary>
    /// <summary>
    /// The harness holds a raw <see cref="ServiceProvider"/>, not an
    /// <c>IHost</c> — this adapter realizes the relay's
    /// <see cref="IHostLifetimePort"/> over <c>GetServices&lt;IHostedService&gt;()</c>
    /// so <see cref="StartHostedServicesStep"/> runs the same as production.
    /// </summary>
    private sealed class HarnessLifetimePort : IHostLifetimePort
    {
        private readonly IReadOnlyList<IHostedService> _services;

        public HarnessLifetimePort(IServiceProvider serviceProvider)
        {
            _services = serviceProvider.GetServices<IHostedService>().ToList();
        }

        public async Task StartAsync(CancellationToken ct = default)
        {
            foreach (var service in _services)
            {
                await service.StartAsync(ct).ConfigureAwait(false);
            }
        }

        public async Task StopAsync(CancellationToken ct = default)
        {
            for (var i = _services.Count - 1; i >= 0; i--)
            {
                await _services[i].StopAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private sealed class InMemoryRelayIdentityKeyStore : ILocalIdentityKeyStore
    {
        private readonly PublicIdentityId _identityId;
        private readonly EphemeralPrivateKey _privateKey;
        private readonly IdentityKey _publicKey;
        private readonly ProfileKey _profileKey;

        public IdentityKey PublicKey => _publicKey;

        public InMemoryRelayIdentityKeyStore(PublicIdentityId identityId, EphemeralPrivateKey privateKey, IdentityKey publicKey)
        {
            _identityId = identityId;
            _privateKey = privateKey;
            _publicKey = publicKey;
            _profileKey = ProfileKey.Generate();
        }

        public Task<EphemeralPrivateKey?> GetIdentityPrivateKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
            => Task.FromResult(identityId == _identityId ? EphemeralPrivateKey.FromSpan(_privateKey.Span) : null);

        public Task<IdentityKey?> GetIdentityPublicKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
            => Task.FromResult(identityId == _identityId ? _publicKey : null);

        public Task<ProfileKey?> GetProfileKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
            => Task.FromResult(identityId == _identityId ? _profileKey : null);

        public Task SaveIdentityKeysAsync(PublicIdentityId identityId, EphemeralPrivateKey privateKey, IdentityKey publicKey, ProfileKey profileKey, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<ProfileKey> RotateProfileKeyAsync(PublicIdentityId identityId, CancellationToken ct = default)
            => Task.FromResult(_profileKey);

        public Task DeleteIdentityKeysAsync(PublicIdentityId identityId, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    /// <summary>
    /// Harness-local adapter (T3B): bridges the infrastructure
    /// <see cref="IRelayServerSecretParamsProvider"/> registration to the shared
    /// lifecycle engine's <see cref="IServerSecretParamsProvider"/> port so
    /// <see cref="ResolveRelayIdentityStep"/> eagerly validates the same real
    /// params on every boot. Thin delegation only — no behavior.
    /// </summary>
    private sealed class ServerSecretParamsPortAdapter : IServerSecretParamsProvider
    {
        private readonly IRelayServerSecretParamsProvider _inner;

        public ServerSecretParamsPortAdapter(IRelayServerSecretParamsProvider inner)
        {
            _inner = inner;
        }

        public Task<ServerSecretParamsBytes> GetOrCreateAsync(
            PublicIdentityId relayIdentityId,
            CancellationToken ct = default)
            => _inner.GetOrCreateAsync(relayIdentityId, ct);
    }

    public async ValueTask DisposeAsync()
    {
        // Shared shutdown path — reverse-order, best-effort teardown of whatever the
        // startup workflow pushed (transport → STUN), mirroring the production host.
        await new RelayShutdownWorkflow(_serviceProvider.GetService<ILogger<RelayShutdownWorkflow>>() ?? NullLogger<RelayShutdownWorkflow>.Instance)
            .RunAsync(_lifecycleContext)
            .ConfigureAwait(false);

        await _server.DisposeAsync().ConfigureAwait(false);
        var stunService = _serviceProvider.GetService<UdpStunResponderService>();
        if (stunService != null)
        {
            await stunService.DisposeAsync().ConfigureAwait(false);
        }
        await _serviceProvider.DisposeAsync().ConfigureAwait(false);
        if (_keeperConnection is not null)
        {
            await _keeperConnection.DisposeAsync().ConfigureAwait(false);
        }

        foreach (var dir in new[] { _blobStorageDir, _secretsDir })
        {
            if (dir is not null && Directory.Exists(dir))
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch
                {
                    // Best-effort directory cleanup
                }
            }
        }
    }
}
