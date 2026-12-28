namespace Percolator.ApplicationIntegrationTests.Harness;

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
using Percolator.PluginSdk.Events;

public sealed class TestRelayServer : IAsyncDisposable
{
    private readonly SqliteConnection? _keeperConnection;
    private readonly ServiceProvider _serviceProvider;
    private readonly KestrelPeerTransportServer _server;
    private readonly RelayHostingPolicyHolder _policyHolder;
    private readonly string _blobStorageDir;

    public PublicIdentityId RelayIdentityId { get; }
    public IdentityKey RelaySigningPublicKey { get; }
    public RelayEndpoint Endpoint { get; private set; } = null!;
    public RelayHostingPolicy Policy
    {
        get => _policyHolder.GetPolicy();
        set => _policyHolder.UpdatePolicy(value);
    }
    public IServiceProvider Services => _serviceProvider;

    private TestRelayServer(
        SqliteConnection? keeperConnection,
        ServiceProvider serviceProvider,
        KestrelPeerTransportServer server,
        RelayHostingPolicyHolder policyHolder,
        string blobStorageDir,
        PublicIdentityId relayIdentityId,
        IdentityKey relaySigningPublicKey)
    {
        _keeperConnection = keeperConnection;
        _serviceProvider = serviceProvider;
        _server = server;
        _policyHolder = policyHolder;
        _blobStorageDir = blobStorageDir;
        RelayIdentityId = relayIdentityId;
        RelaySigningPublicKey = relaySigningPublicKey;
    }

    /// <summary>
    /// Starts a test relay. When <paramref name="postgresOptions"/> is supplied the
    /// relay's persistence runs on Postgres (<see cref="PostgresServiceCollectionExtensions.AddPercolatorRelayPostgresPersistence"/>);
    /// otherwise it uses the default in-memory Sqlite provider. Provider parity for
    /// integration suites is selected purely through this parameter (§5.5 Phase C).
    /// </summary>
    public static async Task<TestRelayServer> StartAsync(
        RelayHostingPolicy? initialPolicy = null,
        AuthenticatedMemberRateLimiterOptions? rateLimiterOptions = null,
        PostgresRelayStorageOptions? postgresOptions = null)
    {
        SqliteConnection? keeperConnection = null;
        string? sqliteConnectionString = null;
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
                await initDb.Database.EnsureCreatedAsync().ConfigureAwait(false);
            }
        }
        var policyHolder = new RelayHostingPolicyHolder(initialPolicy ?? RelayHostingPolicy.Default);
        var blobDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Percolator",
            "TestRelayBlobs",
            Guid.NewGuid().ToString("N"));

        // Generate the relay's Ed25519 signing keypair up front so the canonical
        // RelayIdentityId is derived from it (matching DeriveRelayIdentityId).
        var relayCrypto = new SignalCryptoEngine(new CryptographyOptions());
        var (relayPriv, relayPub) = relayCrypto.GenerateEphemeralKeyPair();
        var relayIdentityId = RelayRegistration.DeriveRelayIdentityId(IdentityKey.FromSpan(relayPub.Span));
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
            // Postgres persistence no longer supplies root secrets (D-6) — the
            // composition root provides them; in-memory doubles here.
            services.AddSingleton<IRelayServerSecretParamsProvider>(
                new InMemoryRelayServerSecretParamsProvider());
        }

        services.AddSingleton(rateLimiterOptions ?? new AuthenticatedMemberRateLimiterOptions());
        services.AddSingleton<IAuthenticatedMemberRateLimiter, InMemoryAuthenticatedMemberRateLimiter>();
        services.AddSingleton(new CryptographyOptions());
        services.AddSingleton<ICryptoEngine, SignalCryptoEngine>();
        services.AddSingleton<IGroupWireCodec, Percolator.Infrastructure.Serialization.ProtobufGroupWireCodec>();
        services.AddScoped<RelayAciProofOfPossessionService>();
        var relayKeyStore = new InMemoryRelayIdentityKeyStore(relayIdentityId, relayPriv, IdentityKey.FromSpan(relayPub.Span));
        services.AddSingleton<ILocalIdentityKeyStore>(relayKeyStore);
        services.AddSingleton<IRelaySigningKeyProvider>(new LocalIdentityStoreRelaySigningKeyProvider(relayKeyStore));
        services.AddSingleton(typeof(PublicIdentityId), relayIdentityId);

        services.AddSingleton<InMemoryEventBus>();
        services.AddSingleton<IEventBus>(sp => sp.GetRequiredService<InMemoryEventBus>());
        services.AddSingleton<IEventPublisher>(sp => sp.GetRequiredService<InMemoryEventBus>());
        services.AddSingleton<IEventSubscriber>(sp => sp.GetRequiredService<InMemoryEventBus>());

        services.AddScoped<IExchangeRegistrationModerationService, ExchangeRegistrationModerationService>();
        services.AddSingleton<ILocalChunkStore>(new LocalFileChunkStore(blobDir));

        services.AddPercolatorRelayServer(relayIdentityId);

        services.AddSingleton(new UdpStunResponderOptions { BindAddress = IPAddress.Loopback, Port = 0 });
        services.AddSingleton<UdpStunResponderService>();
        services.AddSingleton<IUdpStunEndpointProvider>(sp => sp.GetRequiredService<UdpStunResponderService>());

        var serviceProvider = services.BuildServiceProvider();
        if (postgresOptions is not null)
        {
            await serviceProvider.GetRequiredService<IRelayDatabaseMigrator>()
                .MigrateAsync()
                .ConfigureAwait(false);
        }
        await serviceProvider.GetRequiredService<IRelayServerSecretParamsProvider>()
            .GetOrCreateAsync(relayIdentityId)
            .ConfigureAwait(false);
        var certProvider = serviceProvider.GetRequiredService<ITransportCertificateProvider>();
        var stunService = serviceProvider.GetRequiredService<UdpStunResponderService>();
        await stunService.StartAsync(CancellationToken.None).ConfigureAwait(false);

        var server = new KestrelPeerTransportServer(certProvider, serviceProvider, new PeerTransportServerOptions());

        await server.StartAsync(IPAddress.Loopback, new PortNumber(0)).ConfigureAwait(false);
        var boundPort = server.BoundPort!.Value.Value;

        return new TestRelayServer(keeperConnection, serviceProvider, server, policyHolder, blobDir, relayIdentityId, relayKeyStore.PublicKey)
        {
            Endpoint = RelayEndpoint.FromHostAndPort("127.0.0.1", boundPort)
        };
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
    /// Minimal in-memory identity key store for the test relay using a real Ed25519/X25519 keypair
    /// so native sealed-sender server/sender certificates verify cleanly against <see cref="PublicKey"/>.
    /// </summary>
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
    /// In-memory ServerSecretParams for the Postgres test relay path — real zkgroup
    /// params generated once (the relay boots real sealed-sender verification), held
    /// outside the database per the D-6 root-secret externalization.
    /// </summary>
    private sealed class InMemoryRelayServerSecretParamsProvider : IRelayServerSecretParamsProvider
    {
        private readonly ServerSecretParamsBytes _params;

        public InMemoryRelayServerSecretParamsProvider()
        {
            _params = new ZkgroupCryptographyService().GenerateServerSecretParams();
        }

        public Task<ServerSecretParamsBytes> GetOrCreateAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
            => Task.FromResult(_params);
    }

    public async ValueTask DisposeAsync()
    {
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

        if (Directory.Exists(_blobStorageDir))
        {
            try
            {
                Directory.Delete(_blobStorageDir, recursive: true);
            }
            catch
            {
                // Best-effort directory cleanup
            }
        }
    }
}
