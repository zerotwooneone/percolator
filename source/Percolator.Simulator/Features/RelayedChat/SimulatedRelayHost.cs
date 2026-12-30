using System;
using System.IO;
using System.Net;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Hosting;
using Percolator.Application.Ports;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Endpoints;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Vault;
#if WINDOWS
using Percolator.Infrastructure.Windows.Security;
#endif
using Percolator.Simulator.Features.Logging;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.RichChatAndProfiles;
using Percolator.Simulator.Features.Topology;
using Percolator.Simulator.Features.Telemetry;
using R3;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Simulator.Features.RelayedChat;

internal sealed class SimulatorRelayDbContextFactory : IDbContextFactory<PercolatorDbContext>
{
    private readonly DbContextOptions<PercolatorDbContext> _options;

    public SimulatorRelayDbContextFactory(DbContextOptions<PercolatorDbContext> options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public PercolatorDbContext CreateDbContext() => new(_options);
}

internal sealed class SimulatedRelayHost : ISimulatedRelayHost
{
    private readonly MasterKeyHandle _masterKeyHandle = MasterKeyHandle.GenerateRandom();
    private readonly ISimulatorLogSink _logSink;
    private readonly IVirtualClockStateService _virtualClock;
    private readonly IPortReservationService _portReservationService;
    private readonly IProtocolTelemetrySink? _telemetrySink;
    private readonly string _relayTempDirectory;
    private readonly ReactiveProperty<bool> _isOnline = new(false);
    private readonly Subject<ExchangeDomainEvent> _events = new();
    private SimulatorNotifyingRelayCapabilityStoreDecorator? _capabilityStore;
    private IRelayMailboxCapabilityStore? _chaosCapabilityStore;
    private SimulatorNotifyingRelayPreKeyRepositoryDecorator? _preKeyRepository;
    private SimulatorRelayQueryService? _queryService;
    private readonly RelayHostingPolicyHolder _policyHolder = new(new RelayHostingPolicy(
        RelayRegistrationStrategy.Open,
        autoApproveLocalhost: true,
        enabledFeatures: RelayFeatureFlags.All));
    private IExchangeRegistrationModerationService? _moderationService;
    private readonly bool _listenOnLan;
    private readonly string _advertisedHost;
    private WebApplication? _app;
    private bool _isRunning;
    private bool _disposed;

    public SimulatedNodeId Id { get; }
    public string DisplayName { get; }
    public int BoundPort { get; private set; }
    public Uri BoundEndpoint { get; private set; }
    public RelayEndpoint Endpoint => RelayEndpoint.FromHostAndPort(_advertisedHost, BoundPort);
    public ReadOnlyReactiveProperty<bool> IsOnline => _isOnline;
    public Observable<ExchangeDomainEvent> Events => _events;
    public RelayHostingPolicy Policy
    {
        get => _policyHolder.GetPolicy();
        set => _policyHolder.UpdatePolicy(value);
    }
    public async Task PurgeMailboxAsync(RelayDeviceAccountId account, CancellationToken ct = default)
    {
        if (_chaosCapabilityStore is null)
        {
            throw new InvalidOperationException("Relay host not started.");
        }
        await _chaosCapabilityStore.PurgeMailboxAsync(account, ct).ConfigureAwait(false);
    }
    private PublicIdentityId? _relayIdentityId;
    public PublicIdentityId RelayIdentityId => _relayIdentityId ?? throw new InvalidOperationException("Relay host not started.");
    private IdentityKey? _relaySigningPublicKey;
    public IdentityKey RelaySigningPublicKey => _relaySigningPublicKey ?? throw new InvalidOperationException("Relay host not started.");


    public ISimulatorRelayQueryService QueryService => _queryService ?? throw new InvalidOperationException("Relay host not started.");
    public IRelayPreKeyRepository PreKeyRepository => _preKeyRepository ?? throw new InvalidOperationException("Relay host not started.");
    public IRelayQueueChaosController ChaosController => _capabilityStore ?? throw new InvalidOperationException("Relay host not started.");
    public IExchangeRegistrationModerationService ModerationService => _moderationService ?? throw new InvalidOperationException("Relay host not started.");

    public int TotalHeldEnvelopeCount => _capabilityStore?.TotalEnvelopeCount ?? 0;
    public int TotalHostedOpkCount => _preKeyRepository?.GetTotalHostedOpkCount() ?? 0;

    public SimulatedRelayHost(
        SimulatedNodeId id,
        string displayName,
        int port,
        ISimulatorLogSink logSink,
        IVirtualClockStateService virtualClock,
        IPortReservationService portReservationService,
        IProtocolTelemetrySink? telemetrySink = null,
        bool listenOnLan = false,
        string? advertisedHost = null)
    {
        Id = id;
        DisplayName = displayName;
        BoundPort = port;
        _listenOnLan = listenOnLan;
        _advertisedHost = listenOnLan
            ? (string.IsNullOrWhiteSpace(advertisedHost) ? LanAddressDetector.DetectPrimaryLanIpv4() : advertisedHost.Trim())
            : LanAddressDetector.LoopbackHost;
        BoundEndpoint = new Uri($"percolator://{_advertisedHost}:{BoundPort}");
        _logSink = logSink ?? throw new ArgumentNullException(nameof(logSink));
        _virtualClock = virtualClock ?? throw new ArgumentNullException(nameof(virtualClock));
        _portReservationService = portReservationService ?? throw new ArgumentNullException(nameof(portReservationService));
        _telemetrySink = telemetrySink;

        _relayTempDirectory = Path.Combine(Path.GetTempPath(), "PercolatorSim", $"relay_{Id.Value:N}");
        Directory.CreateDirectory(_relayTempDirectory);
    }

    public async Task SetOnlineAsync(bool online, CancellationToken ct = default)
    {
        if (online)
        {
            await StartAsync(ct);
        }
        else
        {
            await StopAsync(ct);
        }
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        if (_isRunning) return;

#if !WINDOWS
        if (OperatingSystem.IsWindows())
        {
            var errorMsg = "Relay host cannot start: Running on Windows under the generic 'net10.0' build target without Windows SChannel TLS infrastructure. " +
                           "Please launch under the Windows target ('net10.0-windows10.0.19041.0').";
            _logSink.Log(new SimulatorLogEntry(
                DateTimeOffset.UtcNow,
                LogLevel.Critical,
                DisplayName,
                Id,
                "PlatformGuard",
                errorMsg));
            throw new PlatformNotSupportedException(errorMsg);
        }
#endif

        ITransportCertificateProvider certProvider;
#if WINDOWS
        certProvider = new WindowsSChannelCertificateProvider(Path.Combine(_relayTempDirectory, "Certs"));
#else
        certProvider = new InMemoryTransportCertificateProvider();
#endif

        var cert = await certProvider.GetOrCreateServerCertificateAsync(ct);

        // 1. Initialize SQLite DbContext factory for Relay
        var dbPath = Path.Combine(_relayTempDirectory, "relay.db");
        var dbOptions = new DbContextOptionsBuilder<PercolatorDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .AddInterceptors(new SqlCipherPragmaInterceptor(_masterKeyHandle, new VaultStorageOptions { UseEncryption = false }))
            .Options;

        var contextFactory = new SimulatorRelayDbContextFactory(dbOptions);

        using (var initContext = contextFactory.CreateDbContext())
        {
            try
            {
                var creator = initContext.GetService<IRelationalDatabaseCreator>();
                await creator.CreateTablesAsync(ct);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
            {
                // Tables already created
            }
        }

        var notificationBroker = new Percolator.Infrastructure.Transport.InMemoryMailboxNotificationBroker(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Percolator.Infrastructure.Transport.InMemoryMailboxNotificationBroker>.Instance);
        _capabilityStore = new SimulatorNotifyingRelayCapabilityStoreDecorator(
            Id,
            new SqliteRelayMailboxCapabilityStore(contextFactory, _virtualClock, notificationBroker,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<SqliteRelayMailboxCapabilityStore>.Instance),
            contextFactory,
            evt => _events.OnNext(evt));

        _chaosCapabilityStore = _capabilityStore;

        _queryService = new SimulatorRelayQueryService(contextFactory);

        var sqlitePreKeyRepo = new SqliteRelayPreKeyRepository(contextFactory);
        _preKeyRepository = new SimulatorNotifyingRelayPreKeyRepositoryDecorator(sqlitePreKeyRepo, Id);

        var profileRepo = new SqliteRelayProfileRepository(contextFactory);
        var chunkStore = new LocalFileChunkStore(Path.Combine(_relayTempDirectory, "Chunks"));
        var ledgerRepo = new SqliteRelayLedgerRepository(contextFactory);
        var cryptoEngine = new SignalCryptoEngine(new CryptographyOptions());
        var zkEngine = new ZkgroupCryptographyService();
        var serverSecretParamsProvider = new SqliteRelayServerSecretParamsProvider(contextFactory, zkEngine);
        var aciPinRepository = new SqliteRelayAciIdentityKeyPinRepository(contextFactory);
        var aciPopService = new RelayAciProofOfPossessionService(aciPinRepository, _preKeyRepository, TimeProvider.System);

        // The group relay endpoint signs commit/read responses with the relay identity
        // key. The signing-key row is keyed under the node's stable storage identity so
        // restarts can locate it; the canonical RelayIdentityId is then derived from
        // the signing key.
        var identityKeyStore = new SqliteLocalIdentityKeyStore(contextFactory);
        var storageIdentityId = new PublicIdentityId(Id.Value);
        var existingRelayPub = await identityKeyStore.GetIdentityPublicKeyAsync(storageIdentityId, ct).ConfigureAwait(false);
        if (existingRelayPub is null)
        {
            var (relayPriv, relayPub) = cryptoEngine.GenerateEphemeralKeyPair();
            var pubKey = IdentityKey.FromSpan(relayPub.Span);
            using (relayPriv)
            {
                await identityKeyStore.SaveIdentityKeysAsync(
                    storageIdentityId, relayPriv, pubKey, ProfileKey.Generate(), ct).ConfigureAwait(false);
            }
            _relaySigningPublicKey = pubKey;
        }
        else
        {
            _relaySigningPublicKey = existingRelayPub;
        }
        _relayIdentityId = RelayRegistration.DeriveRelayIdentityId(_relaySigningPublicKey);

        // The gRPC endpoint resolves signing material under the canonical derived id —
        // mirror the node's stored keypair under it when absent.
        if (await identityKeyStore.GetIdentityPublicKeyAsync(_relayIdentityId.Value, ct).ConfigureAwait(false) is null)
        {
            var storedPriv = await identityKeyStore.GetIdentityPrivateKeyAsync(storageIdentityId, ct).ConfigureAwait(false);
            var storedPub = await identityKeyStore.GetIdentityPublicKeyAsync(storageIdentityId, ct).ConfigureAwait(false);
            var storedProfileKey = await identityKeyStore.GetProfileKeyAsync(storageIdentityId, ct).ConfigureAwait(false);
            try
            {
                if (storedPriv is not null && storedPub is not null && storedProfileKey is not null)
                {
                    await identityKeyStore.SaveIdentityKeysAsync(
                        _relayIdentityId.Value, storedPriv, storedPub, storedProfileKey, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                storedPriv?.Dispose();
                storedProfileKey?.Dispose();
            }
        }

        // Seed the relay's zkgroup server parameters once per relay database so group
        // verification and credential issuance always use the same persisted parameters.
        await serverSecretParamsProvider.GetOrCreateAsync(RelayIdentityId, ct).ConfigureAwait(false);

        // 2. Build Kestrel WebApplication with gRPC endpoints
        var builder = WebApplication.CreateBuilder();

        builder.WebHost.ConfigureKestrel(options =>
        {
            var bindIp = _listenOnLan ? IPAddress.Any : IPAddress.Loopback;
            options.Listen(bindIp, BoundPort, listenOptions =>
            {
                listenOptions.Protocols = HttpProtocols.Http2;
                listenOptions.UseHttps(cert, httpsOptions =>
                {
                    httpsOptions.SslProtocols = SslProtocols.Tls13;
                });
            });
        });

        builder.Services.AddGrpc(grpcOptions =>
        {
            if (_telemetrySink != null)
            {
                grpcOptions.Interceptors.Add<SimulatorGrpcTelemetryServerInterceptor>();
            }
        });
        if (_telemetrySink != null)
        {
            builder.Services.AddSingleton(new SimulatorGrpcTelemetryServerInterceptor(_telemetrySink, DisplayName));
        }
        builder.Services.AddLogging(lb =>
        {
            lb.ClearProviders();
            lb.SetMinimumLevel(LogLevel.Warning);
        });

        var localAssociationRepo = new SqliteLocalRelayAssociationRepository(contextFactory);
        var sqlitePendingRegistrationRepo = new SqlitePendingMailboxRegistrationRepository(contextFactory);
        var pendingRegistrationRepo = new SimulatorNotifyingPendingMailboxRegistrationRepositoryDecorator(
            sqlitePendingRegistrationRepo,
            evt => _events.OnNext(evt));
        var rateLimiter = new InMemoryAuthenticatedMemberRateLimiter(new AuthenticatedMemberRateLimiterOptions());
        _moderationService = new ExchangeRegistrationModerationService(pendingRegistrationRepo);

        builder.Services.AddSingleton<Percolator.Domain.Common.IDateTimeProvider>(_virtualClock);
        builder.Services.AddSingleton<IRelayHostingPolicyProvider>(_policyHolder);
        builder.Services.AddSingleton<ILocalRelayAssociationRepository>(localAssociationRepo);
        builder.Services.AddSingleton<IPendingMailboxRegistrationRepository>(pendingRegistrationRepo);
        builder.Services.AddSingleton<IAuthenticatedMemberRateLimiter>(rateLimiter);
        builder.Services.AddSingleton<IExchangeRegistrationModerationService>(_moderationService);
        builder.Services.AddSingleton<IRelayLedgerRepository>(ledgerRepo);
        builder.Services.AddSingleton<IRelayPreKeyRepository>(_preKeyRepository);
        builder.Services.AddSingleton<IRelayMailboxCapabilityStore>(_chaosCapabilityStore);
        builder.Services.AddSingleton<IRelayProfileRepository>(profileRepo);
        builder.Services.AddSingleton<ILocalChunkStore>(chunkStore);
        builder.Services.AddSingleton(new BlobStagingOptions(Path.Combine(_relayTempDirectory, "Chunks")));
        builder.Services.AddSingleton<Percolator.Domain.Security.Ports.ICryptoEngine>(cryptoEngine);
        builder.Services.AddSingleton<IRelayServerSecretParamsProvider>(serverSecretParamsProvider);
        builder.Services.AddSingleton<IRelayAciIdentityKeyPinRepository>(aciPinRepository);
        builder.Services.AddSingleton(aciPopService);
        builder.Services.AddSingleton<Percolator.Domain.Identities.Ports.ILocalIdentityKeyStore>(identityKeyStore);
        builder.Services.AddSingleton<Percolator.Domain.Identities.Ports.IRelaySigningKeyProvider>(new LocalIdentityStoreRelaySigningKeyProvider(identityKeyStore));
        builder.Services.AddSingleton(typeof(PublicIdentityId), RelayIdentityId);
        builder.Services.AddSingleton<IUdpStunEndpointProvider>(new NullUdpStunEndpointProvider());
        builder.Services.AddSingleton<IDbContextFactory<PercolatorDbContext>>(contextFactory);
        // Pre-register the SAME broker instance the hand-built store uses —
        // AddPercolatorRelayServer's TryAddSingleton then yields, so the store
        // and AuthenticatedRelayEndpoint share one fanout (live push would
        // silently split otherwise).
        builder.Services.AddSingleton<Percolator.Domain.Delivery.Ports.IMailboxNotificationBroker>(notificationBroker);

        // All simulated personas share one loopback source address — widen the
        // per-IP ingress budget so scenarios exercise product logic instead of
        // the internet-facing flood bound.
        builder.Services.AddSingleton(new Percolator.Infrastructure.Transport.PreAuthRateLimiterOptions
        {
            IngressBurst = 100_000,
            IngressRefillPerMinute = 100_000,
            AuthFailureThreshold = 100_000
        });

        builder.Services.AddPercolatorRelayServer(RelayIdentityId);

        _app = builder.Build();

        _app.MapGrpcService<UnauthenticatedDeliveryEndpoint>();
        _app.MapGrpcService<AuthenticatedRelayEndpoint>();
        _app.MapGrpcService<AnonymousGroupRelayEndpoint>();
        _app.MapGrpcService<ExchangeSwarmTrackerEndpoint>();
        _app.MapGrpcService<ExchangeTransferPipeEndpoint>();

        await _app.StartAsync(ct);
        _isRunning = true;
        _isOnline.Value = true;

        BoundEndpoint = new Uri($"percolator://{_advertisedHost}:{BoundPort}");

        _logSink.Log(new SimulatorLogEntry(
            DateTimeOffset.UtcNow,
            LogLevel.Information,
            DisplayName,
            Id,
            "RelayLifecycle",
            _listenOnLan
                ? $"Relay host started on LAN (0.0.0.0:{BoundPort}), advertised as percolator://{_advertisedHost}:{BoundPort}"
                : $"Relay host started and listening on percolator://{_advertisedHost}:{BoundPort}"));
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (!_isRunning || _app == null) return;

        await _app.StopAsync(ct);
        await _app.DisposeAsync();
        _app = null;
        _isRunning = false;
        _isOnline.Value = false;

        _logSink.Log(new SimulatorLogEntry(
            DateTimeOffset.UtcNow,
            LogLevel.Information,
            DisplayName,
            Id,
            "RelayLifecycle",
            "Relay host stopped."));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        if (_app != null)
        {
            await _app.StopAsync().ConfigureAwait(false);
            await _app.DisposeAsync().ConfigureAwait(false);
            _app = null;
        }

        _masterKeyHandle.Dispose();
        _portReservationService.ReleasePort(BoundPort);

        try
        {
            if (Directory.Exists(_relayTempDirectory))
            {
                Directory.Delete(_relayTempDirectory, recursive: true);
            }
        }
        catch
        {
            // Best effort cleanup
        }
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

file sealed class NullUdpStunEndpointProvider : IUdpStunEndpointProvider
{
    public IPEndPoint? BoundEndpoint => null;
    public bool IsRunning => false;
}
