using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Egress;
using Percolator.Application.Handshake;
using Percolator.Application.Hosting;
using Percolator.Application.Ingress;
using Percolator.Application.Invitations;
using Percolator.Application.Profiles;
using Percolator.Application.Routing;
using Percolator.Application.Services;
using Percolator.Application.Session;
using Percolator.Application.Session.Ports;
using Percolator.Application.Sessions;
using Percolator.Apps.Chat.Features.Groups;
using Percolator.Domain.Delivery.Hosting;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Infrastructure.DependencyInjection;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Percolator.Application.Ports;
using Percolator.PluginSdk.Events;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Introductions;
using Percolator.Apps.Chat.Features.Messaging;

using Percolator.Apps.Chat.Ingress;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.Adapters;
using Percolator.Infrastructure.Common;
using Percolator.Infrastructure.Events;
using Percolator.Infrastructure.Maintenance;
using Percolator.Infrastructure.Persistence.Maintenance;
using Percolator.Application.Connections;
using Percolator.Application.Identities;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Queries;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Persistence.Workflows;
using Percolator.Infrastructure.Plugins.BlobStorage;
using Percolator.Infrastructure.Plugins.FileTransfer;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Serialization;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Transport.Endpoints;
using Percolator.Infrastructure.Persistence.Workers;
using Percolator.Infrastructure.Transport.Workers;
using Percolator.Infrastructure.Vault;
using Percolator.PluginSdk;
/// <summary>
/// SQLCipher-backed SQLite persistence slices: vault bootstrap/session primitives, the keyed
/// <see cref="IDbContextFactory{PercolatorDbContext}"/> composition, all <c>Sqlite*</c> adapters,
/// teardown workflows, and repository-maintenance workers. Lives in
/// <c>Percolator.Infrastructure.Sqlite</c> so provider-specific composition stays out of core.
/// </summary>
public static class SqliteInfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddBootstrapInfrastructure(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        SQLitePCL.Batteries_V2.Init();

        services.TryAddSingleton<PortReservationService>();
        services.TryAddSingleton<IPortReservationService>(sp => sp.GetRequiredService<PortReservationService>());
        services.TryAddSingleton<ISimulatedPortReservationService>(sp => sp.GetRequiredService<PortReservationService>());
        services.AddSingleton<VaultStorageOptions>();
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddSingleton<IHeaderStorage, ProtobufHeaderStorage>();
        services.AddSingleton<IDuressWipeHandler, DuressWipeHandler>();
        services.AddSingleton<IVaultEnvelopePacker, VaultEnvelopePacker>();
        services.AddSingleton<IDatabaseCanaryProbe, DatabaseCanaryProbe>();
        // Real schema migrator — opens a keyed DbContext with the just-verified master key
        // before any repositories exist ([DEC-CANARY-ERROR26-UNWRAP]).
        services.AddSingleton<IDatabaseMigrator, SqlCipherSchemaMigrator>();
        // ISessionHostFactory is executable-owned (Desktop registers DesktopStage2SessionFactory);
        // resolving the coordinator without one fails fast at resolution — intended.
        services.AddSingleton<IDatabaseUnlockCoordinator>(sp => new SqlCipherDatabaseUnlockCoordinator(
            sp.GetRequiredService<IHeaderStorage>(),
            sp.GetRequiredService<IVaultEnvelopePacker>(),
            sp.GetRequiredService<IDatabaseCanaryProbe>(),
            sp.GetRequiredService<IDatabaseMigrator>(),
            sp.GetRequiredService<ISessionHostFactory>(),
            sp.GetRequiredService<IDuressWipeHandler>(),
            sp.GetRequiredService<VaultStorageOptions>()));

        return services;
    }

    /// <summary>
    /// Thin aggregator over the session-composition slices — kept so test/simulator hosts
    /// keep a one-line composition. The Desktop executable composes the same slices inside
    /// <see cref="ISessionHostFactory"/> plus its own session registrations.
    /// </summary>
    public static IServiceCollection AddAuthenticatedInfrastructure(
        this IServiceCollection services,
        IMasterKeyHandle masterKeyHandle,
        VaultStorageOptions? options = null,
        IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(masterKeyHandle);
        options ??= new VaultStorageOptions();

        services.AddSessionCoreInfrastructure(masterKeyHandle, options);
        services.AddVaultPersistenceInfrastructure();
        services.AddTransportInfrastructure();
        services.AddSessionLifecycleInfrastructure();
        services.AddChatInfrastructure();
        services.AddBlobStorageInfrastructure();
        services.AddFileTransferInfrastructure();

        return services;
    }

    /// <summary>
    /// Master key, vault options, connection interceptor, event bus, and platform/crypto
    /// singletons. The only parameterized slice — the rest read these registered
    /// singletons via <c>sp</c>.
    /// </summary>
    public static IServiceCollection AddSessionCoreInfrastructure(
        this IServiceCollection services,
        IMasterKeyHandle masterKeyHandle,
        VaultStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(masterKeyHandle);
        ArgumentNullException.ThrowIfNull(options);

        SQLitePCL.Batteries_V2.Init();

        services.AddSingleton(masterKeyHandle);
        services.AddSingleton(options);
        services.AddSingleton<DbConnectionInterceptor, SqlCipherPragmaInterceptor>();

        // Event Bus
        services.AddSingleton<InMemoryEventBus>();
        services.AddSingleton<IEventBus>(sp => sp.GetRequiredService<InMemoryEventBus>());
        services.AddSingleton<IEventPublisher>(sp => sp.GetRequiredService<InMemoryEventBus>());
        services.AddSingleton<IEventSubscriber>(sp => sp.GetRequiredService<InMemoryEventBus>());

        // Active-persona registry — seeded by the composition root before StartAsync so
        // hosted workers observe a populated set on their first reconciliation.
        services.AddSingleton<IActiveIdentitySet, ActiveIdentitySet>();

        // Platform & Cryptography Singletons
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<CryptographyOptions>();
        services.AddSingleton<ICryptoEngine, SignalCryptoEngine>();
        // One crypto service instance backs both the client-side prover port and the
        // relay-side verifier port so presentation generation/verification stay aligned.
        services.AddSingleton<ZkgroupCryptographyService>();
        services.AddSingleton<IZkProofEngine>(sp => sp.GetRequiredService<ZkgroupCryptographyService>());
        services.AddSingleton<IZkGroupVerifier>(sp => sp.GetRequiredService<ZkgroupCryptographyService>());
        services.AddSingleton<IZkGroupCryptoOperations>(sp => sp.GetRequiredService<ZkgroupCryptographyService>());
        services.AddSingleton<ISessionWirePacker, ProtobufSessionWirePacker>();
        services.AddSingleton<IGroupWireCodec, ProtobufGroupWireCodec>();
        services.AddSingleton<IGroupAvatarReferenceSerializer, ProtobufGroupAvatarReferenceSerializer>();
        services.AddSingleton<IPayloadSerializer, ProtobufPayloadSerializer>();
        services.AddSingleton<IProfileMetadataSerializer, ProtobufProfileSerializer>();
        services.AddSingleton<IPeerInvitationCodec, PeerInvitationCodec>();

        return services;
    }

    /// <summary>
    /// Keyed EF Core context factory, ambient scoped context, migrator, repositories &
    /// query services, vault-backed stores, and the repository-maintenance workers.
    /// Ports ctor-injected into session-long-lived objects are singletons over
    /// <see cref="IDbContextFactory{PercolatorDbContext}"/> (CTX-02 lifetime audit);
    /// handler-only ports stay scoped to keep inbound pipelines transaction-correct.
    /// </summary>
    public static IServiceCollection AddVaultPersistenceInfrastructure(this IServiceCollection services)
    {
        // EF Core SQLCipher DbContext pooling — VaultStorageOptions resolved via sp so the
        // slice is composition-root-agnostic (no captured locals).
        services.AddDbContextFactory<PercolatorDbContext>((sp, dbOptions) =>
        {
            var interceptor = sp.GetRequiredService<DbConnectionInterceptor>();
            var options = sp.GetRequiredService<VaultStorageOptions>();
            dbOptions.UseSqlite($"Data Source={options.DatabaseFilePath};Mode=ReadWriteCreate")
                .AddInterceptors(interceptor);
        });

        // Ambient scoped context — handler/inbound pipelines only; UI paths take the factory.
        services.AddScoped(sp =>
        {
            var factory = sp.GetRequiredService<IDbContextFactory<PercolatorDbContext>>();
            return factory.CreateDbContext();
        });

        services.AddScoped<IDatabaseMigrator, SqliteDatabaseMigrator>();

        // Session-bound facade ports — ctor-injected into session objects, so singletons
        // over the pooled context factory (never an ambient scoped context).
        services.AddSingleton<IIdentityProfileRepository, SqliteIdentityProfileRepository>();
        services.AddSingleton<ILocalIdentityKeyStore, SqliteLocalIdentityKeyStore>();
        services.AddSingleton<IRelaySigningKeyProvider, LocalIdentityStoreRelaySigningKeyProvider>();
        services.AddSingleton<IPrivatePreKeyStore, SqlitePrivatePreKeyStore>();
        services.AddSingleton<IRelayRegistrationRepository, SqliteRelayRegistrationRepository>();
        services.TryAddSingleton<IChannelRelayLookup, Percolator.Infrastructure.Channels.ChannelRelayLookup>();
        services.AddSingleton<IRelayDirectory, RelayDirectoryService>();
        services.AddSingleton<IRelayMailboxCapabilityStore, SqliteRelayMailboxCapabilityStore>();
        services.TryAddSingleton<IMailboxNotificationBroker, InMemoryMailboxNotificationBroker>();
        services.TryAddSingleton<PreAuthRateLimiterOptions>();
        services.TryAddSingleton<IPreAuthRateLimiter>(sp =>
            new InMemoryPreAuthRateLimiter(
                sp.GetRequiredService<PreAuthRateLimiterOptions>(),
                sp.GetRequiredService<IDateTimeProvider>()));
        services.AddSingleton<IVaultSettingsStore, SqliteVaultSettingsStore>();

        // Handler repositories & CQRS query services — singleton consumers of the pooled context factory.
        services.AddSingleton<IRatchetSessionRepository, SqliteRatchetSessionRepository>();
        services.AddSingleton<ISenderKeyRecordStore, SqliteSenderKeyRecordStore>();
        services.AddSingleton<IAuthCredentialStore, SqliteAuthCredentialStore>();
        services.AddSingleton<ISignalGroupCipher, SignalInteropGroupCipher>();
        services.AddSingleton<IGroupCredentialsRepository, SqliteGroupCredentialsRepository>();
        services.AddSingleton<ISenderKeyDistributionRepository, SqliteSenderKeyDistributionRepository>();
        services.AddSingleton<IPendingHandshakeRepository, SqlitePendingHandshakeRepository>();
        // Mailbox persist-then-ack spool (DRAIN-05) — singleton factory consumer
        // used by drain workflows.
        services.AddSingleton<IPendingIngressStore, SqlitePendingIngressStore>();

        services.AddSingleton<IOutboxRepository, SqliteOutboxRepository>();
        services.AddSingleton<IOutboxQueryService, SqlOutboxQueryService>();

        services.AddSingleton<IPeerContactRepository, SqlitePeerContactRepository>();
        services.AddSingleton<IPeerContactQueryService, SqlPeerContactQueryService>();
        services.AddSingleton<IPersonaRelayQueryService, SqlPersonaRelayQueryService>();
        services.AddSingleton<IChannelRepository, SqliteChannelRepository>();

        services.AddScoped(sp => new SqliteRelayPreKeyRepository(sp.GetRequiredService<IDbContextFactory<PercolatorDbContext>>()));
        services.AddScoped<IRelayPreKeyRepository>(sp => sp.GetRequiredService<SqliteRelayPreKeyRepository>());
        services.AddSingleton<SqliteRelayProfileRepository>();
        services.AddSingleton<IRelayProfileRepository>(sp => sp.GetRequiredService<SqliteRelayProfileRepository>());
        services.AddSingleton<SqliteRelayLedgerRepository>();
        services.AddSingleton<IRelayLedgerRepository>(sp => sp.GetRequiredService<SqliteRelayLedgerRepository>());
        services.AddSingleton<IPeerProfileRepository, SqlitePeerProfileRepository>();
        services.AddSingleton<IPeerMailboxRoutingRepository, SqlitePeerMailboxRoutingRepository>();

        // Entity teardown workflows — singletons over the pooled context factory; every
        // multi-table delete runs in one transaction and publishes events post-commit.
        services.AddSingleton<IPersonaDeletionWorkflow, SqlitePersonaDeletionWorkflow>();
        services.AddSingleton<IPeerDeletionWorkflow, SqlitePeerDeletionWorkflow>();
        services.AddSingleton<IPeerVerificationWorkflow, PeerVerificationWorkflow>();
        services.AddSingleton<IRelayDeletionWorkflow, SqliteRelayDeletionWorkflow>();

        services.AddScoped<ILocalRelayAssociationRepository, SqliteLocalRelayAssociationRepository>();
        services.AddScoped<IPendingMailboxRegistrationRepository, SqlitePendingMailboxRegistrationRepository>();
        services.AddScoped<IExchangeRegistrationModerationService, Percolator.Application.Hosting.ExchangeRegistrationModerationService>();

                // Relay-host zkgroup + ACI pin persistence adapters (moved out of the transport slice).
        // Relay-host zkgroup services: server secret params are generated once per relay
        // identity and persisted in the encrypted vault; ACI pins are blind TOFU bindings.
        services.AddSingleton<SqliteRelayServerSecretParamsProvider>();
        services.AddSingleton<IRelayServerSecretParamsProvider>(sp => sp.GetRequiredService<SqliteRelayServerSecretParamsProvider>());
        services.AddSingleton<IRelayAciIdentityKeyPinRepository>(sp =>
            new SqliteRelayAciIdentityKeyPinRepository(sp.GetRequiredService<IDbContextFactory<PercolatorDbContext>>()));

        services.AddSingleton<IPeerDeviceRegistrationStore, SqlitePeerDeviceRegistrationStore>();

        services.AddSingleton<IPeerIdentityKeyPinStore, SqlitePeerIdentityKeyPinStore>();
        services.AddSingleton<IGroupStatePersistenceUnit, SqliteGroupStatePersistenceUnit>();

// Repository-maintenance workers
        services.AddHostedService<OutboxRetentionPruner>();
        services.AddHostedService<RelayPreKeyDirectoryPruner>();
        services.AddHostedService<RelayProfileSlotPruner>();
        services.AddHostedService<RelayQueuedEnvelopePruner>();

        return services;
    }

    /// <summary>
    /// Vault-lifecycle primitives needed inside the session container. The Stage-1-only
    /// pieces (ISessionHostFactory, IDatabaseUnlockCoordinator) deliberately stay out —
    /// resolving them in-session would recurse into host composition.
    /// </summary>
    public static IServiceCollection AddSessionLifecycleInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<IHeaderStorage, ProtobufHeaderStorage>();
        services.AddSingleton<IDuressWipeHandler, DuressWipeHandler>();
        services.AddSingleton<IVaultEnvelopePacker, VaultEnvelopePacker>();
        services.AddSingleton<IDatabaseCanaryProbe, DatabaseCanaryProbe>();

        return services;
    }

    public static IServiceCollection AddAuthenticatedInfrastructure(
        this IServiceCollection services,
        IConfiguration? configuration,
        IMasterKeyHandle masterKeyHandle,
        VaultStorageOptions? options = null)
    {
        return services.AddAuthenticatedInfrastructure(masterKeyHandle, options, configuration);
    }

    public static IServiceCollection AddChatInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<IChatMessageRepository, SqlChatMessageRepository>();
        services.AddSingleton<IChatMessageQueryService, SqlChatMessageQueryService>();
        services.AddSingleton<IConversationListQueryService, SqlConversationListQueryService>();
        services.AddSingleton<IGroupMemberQueryService, SqlGroupMemberQueryService>();
        services.AddSingleton<IGroupProfileQueryService, SqlGroupProfileQueryService>();
        services.AddSingleton<IGroupInvitationRepository, SqlGroupInvitationRepository>();
        services.AddSingleton<IGroupInvitationQueryService, SqlGroupInvitationQueryService>();
        services.AddSingleton<IGroupEpochQueryService, SqlGroupEpochQueryService>();
        services.AddSingleton<IPeerIntroductionConsentRepository, SqlPeerIntroductionConsentRepository>();
        services.AddSingleton<IUnknownGroupMessageCacheRepository, SqlUnknownGroupMessageCacheRepository>();


        services.AddHostedService(sp => new DisappearingMessageEvictionWorker(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<ILocalChunkStore>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService(sp => new UnknownGroupMessageCachePruner(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService(sp => new AbandonedInvitePruner(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService(sp => new GroupInvitationExpiryWorker(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService<GroupRosterProfileSyncHost>();

        return services;
    }

    public static IServiceCollection AddFileTransferInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IDesktopFileStorage, PortableDesktopFileStore>();
        services.AddSingleton(new CallbackEndpointValidatorOptions { AllowLan = true, AllowLoopback = true });
        services.AddSingleton<CallbackEndpointValidator>();
        services.AddSingleton<ITransferRateLimiter, TokenBucketRateLimiter>();
        services.AddSingleton<ITransferSessionCertificateStore, SqliteTransferSessionCertificateStore>();
        services.AddSingleton<ITransferSessionTransportStore, SqliteTransferSessionTransportStore>();
        services.AddSingleton<ITransferPeerTransport, TransferPeerTransport>();
        services.AddSingleton<Percolator.Apps.FileTransfer.Ports.INetworkEndpointDiscoveryPort, NetworkInterfaceEndpointDiscoveryPort>();
        services.AddSingleton<IDistributedTrackerPort, GrpcSwarmTrackerClient>();
        services.AddSingleton<ITransferSessionRepository, SqliteTransferSessionRepository>();
        services.AddSingleton<ITransferSessionCheckpointStore, SqliteTransferSessionCheckpointStore>();
        services.AddSingleton<IFileTransferFilterPolicyRepository, SqliteFilterPolicyRepository>();
        services.AddSingleton<IFileTransferQueryService, SqlFileTransferQueryService>();

        services.AddHostedService<TransferOfferReaperWorker>();

        return services;
    }
}
