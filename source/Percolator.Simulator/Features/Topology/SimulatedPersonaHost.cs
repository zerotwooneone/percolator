using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Percolator.Application.Connections;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Egress;
using Percolator.Application.Handshake;
using Percolator.Application.Ports;
using Percolator.Application.Ingress;
using Percolator.Application.Profiles;
using Percolator.Application.Routing;
using Percolator.Application.Services;
using Percolator.Application.Session.Ports;
using Percolator.Apps.Chat.DependencyInjection;
using Percolator.Apps.FileTransfer.DependencyInjection;
using Percolator.Apps.FileTransfer.Ports;
using Percolator.Apps.FileTransfer.Features.IngressControl;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Repositories;
using Percolator.Infrastructure.Plugins.FileTransfer;
using Percolator.Infrastructure.Security;
using Percolator.Infrastructure.Transport;
using Percolator.Infrastructure.Vault;
#if WINDOWS
using Percolator.Infrastructure.Windows.DependencyInjection;
using Percolator.Infrastructure.Windows.Security;
using Percolator.Infrastructure.Windows.Storage;
#endif
using Percolator.Simulator.Features.Chaos;
using Percolator.Simulator.Features.RichChatAndProfiles;
using Percolator.Simulator.Features.Telemetry;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Events;
using Percolator.PluginSdk.Profiles;
using Percolator.Simulator.Features.DirectChat;
using Percolator.Simulator.Features.Logging;
using Percolator.Simulator.Features.RelayedChat;
using R3;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Simulator.Features.Topology;
internal sealed class SimulatedPersonaHost : ISimulatedPersonaHost
{
    private readonly MasterKeyHandle _masterKeyHandle;
    private readonly ISimulatorLogSink _logSink;
    private readonly IVirtualClockStateService _virtualClock;
    private readonly ReactiveProperty<bool> _isListening = new(true);
    private readonly SemaphoreSlim _listeningGate = new(1, 1);
    private readonly SemaphoreSlim _drainGate = new(1, 1);
    private readonly string _nodeTempDirectory;
    private readonly EphemeralPrivateKey _identityPrivateKey;
    private readonly EphemeralPrivateKey _signedPreKeyPrivate;
    private readonly IProtocolTelemetrySink? _telemetrySink;
    private readonly INetworkControlPolicyProvider? _chaosPolicy;
    private IHost? _host;
    private IDisposable? _relayQueueSubscription;
    private IDisposable? _activeIdentitySubscription;
    private bool _disposed;
    public SimulatedNodeId Id { get; }
    public string DisplayName { get; private set; }
    public byte[] IdenticonPng { get; private set; }
    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host not started.");
    public ReadOnlyReactiveProperty<bool> IsListening => _isListening;
    public PublicIdentityId PublicIdentityId { get; }
    public IdentityKey IdentityPublicKey { get; }
    public DhPublicKey SignedPreKeyPublic { get; }
    public DeviceLinkProof SignedPreKeySignature { get; }
    public EphemeralPrivateKey IdentityPrivateKey => _identityPrivateKey;
    public PqPreKeyId PqSignedPreKeyId { get; private set; } = new PqPreKeyId(1u);
    public PqPreKeyPublicBytes PqSignedPreKeyPublic { get; }
    public DeviceLinkProof PqSignedPreKeySignature { get; }
    private readonly PqPreKeyPrivateBytes _pqSignedPreKeyPrivate;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IdentityKey> _relaySigningKeyPins = new(StringComparer.OrdinalIgnoreCase);

    public void PinRelaySigningKey(RelayEndpoint endpoint, IdentityKey relaySigningPublicKey)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        _relaySigningKeyPins[endpoint.Value] = relaySigningPublicKey;
    }

    public RegistrationId RegistrationId { get; }
    public DeliveryToken MailboxDeliveryToken { get; private set; }
    public DrainToken MailboxDrainToken { get; }
    public ISimulatedRelayHost? HomeRelay { get; private set; }
    public ISimulatedRelayHost? GetPrimaryLinkedRelay() => HomeRelay;
    public ProfileKey ProfileKey { get; private set; }
    public uint ProfileRevision { get; private set; } = 1;
    public bool AutoShareProfile { get; set; } = true;
    public bool AutoAcceptGroupInvites { get; set; } = false;
    private bool _allowFileTransfers = false;
    public bool AllowFileTransfers
    {
        get => _allowFileTransfers;
        set
        {
            _allowFileTransfers = value;
            if (_host != null)
            {
                var filter = _host.Services.GetRequiredService<FileTransferIngressFilter>();
                filter.IsEnabled = value;
            }
        }
    }
    public bool RelayOnlyRouting { get; set; } = false;
    public bool AutoAcceptFileTransfers { get; set; } = false;
    public string NodeTempDirectory => _nodeTempDirectory;
    public string NodeDownloadsDirectory { get; }

    public SimulatedPersonaHost(
        SimulatedNodeId id,
        string displayName,
        byte[] identiconPng,
        ISimulatorLogSink logSink,
        IVirtualClockStateService virtualClock,
        IProtocolTelemetrySink? telemetrySink = null,
        INetworkControlPolicyProvider? chaosPolicy = null)
    {
        Id = id;
        DisplayName = displayName;
        IdenticonPng = identiconPng;
        _logSink = logSink ?? throw new ArgumentNullException(nameof(logSink));
        _virtualClock = virtualClock ?? throw new ArgumentNullException(nameof(virtualClock));
        _telemetrySink = telemetrySink;
        _chaosPolicy = chaosPolicy;
        _masterKeyHandle = MasterKeyHandle.GenerateRandom();
        _nodeTempDirectory = Path.Combine(Path.GetTempPath(), "PercolatorSim", $"node_{Id.Value:N}");
        Directory.CreateDirectory(_nodeTempDirectory);
        NodeDownloadsDirectory = Path.Combine(_nodeTempDirectory, "Downloads");
        Directory.CreateDirectory(NodeDownloadsDirectory);
        // Procedural cryptographic identity initialization
        var crypto = new SignalCryptoEngine(new CryptographyOptions());
        var (ikPriv, ikPub) = crypto.GenerateEphemeralKeyPair();
        _identityPrivateKey = ikPriv;
        IdentityPublicKey = IdentityKey.FromSpan(ikPub.Span);
        PublicIdentityId = Domain.Identities.PublicIdentityId.New();
        var (spkPriv, spkPub) = crypto.GenerateEphemeralKeyPair();
        _signedPreKeyPrivate = spkPriv;
        SignedPreKeyPublic = spkPub;
        var sigBytes = crypto.SignEd25519(_identityPrivateKey.Span, SignedPreKeyPublic.Span);
        SignedPreKeySignature = DeviceLinkProof.FromSpan(sigBytes);
        // Post-quantum (ML-KEM-1024) last-resort signed pre-key
        var (pqPriv, pqPub) = crypto.GeneratePqPreKeyPair();
        _pqSignedPreKeyPrivate = pqPriv;
        PqSignedPreKeyPublic = pqPub;
        var pqSigBytes = crypto.SignEd25519(_identityPrivateKey.Span, pqPub.Span);
        PqSignedPreKeySignature = DeviceLinkProof.FromSpan(pqSigBytes);
        // ProfileKey
        ProfileKey = ProfileKey.Generate();
        // Relay tokens
        RegistrationId = RegistrationId.GenerateRandom();
        MailboxDrainToken = DrainToken.GenerateRandom();
        MailboxDeliveryToken = DeliveryToken.DeriveFromProfileKey(ProfileKey);
    }
    public async ValueTask StartAsync(CancellationToken ct = default)
    {
#if !WINDOWS
        if (OperatingSystem.IsWindows())
        {
            var errorMsg = "Persona host cannot start: Running on Windows under the generic 'net10.0' build target without Windows SChannel TLS infrastructure. " +
                           "Please build and launch using the 'net10.0-windows10.0.19041.0' target framework.";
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
        var storageOptions = new VaultStorageOptions
        {
            BaseDirectory = _nodeTempDirectory,
            UseEncryption = false
        };
        var builder = Host.CreateDefaultBuilder();
        builder.ConfigureServices((_, services) =>
        {
            // 1. Core infrastructure registration
            services.AddAuthenticatedInfrastructure(_masterKeyHandle, storageOptions);
            services.AddSingleton<IPeerGrpcChannelFactory>(sp => new SimulatorPeerGrpcChannelFactory(
                sp.GetRequiredService<PeerGrpcChannelFactoryOptions>(),
                _telemetrySink,
                DisplayName,
                _chaosPolicy,
                TimeProvider.System));
            services.AddSingleton<Percolator.Apps.FileTransfer.Ports.INetworkEndpointDiscoveryPort>(_ => new NetworkInterfaceEndpointDiscoveryPort(allowLoopback: true));
            services.AddSingleton<IDateTimeProvider>(_virtualClock);
#if WINDOWS
            // 1b. Windows-specific infrastructure overrides (SChannel TLS 1.3 cert provider & NTFS Sparse Desktop File Store)
            services.AddWindowsInfrastructureOverrides();
            services.AddSingleton<ITransportCertificateProvider>(
                _ => new WindowsSChannelCertificateProvider(Path.Combine(_nodeTempDirectory, "Certs")));
            services.AddSingleton<IDesktopFileStorage>(
                _ => new WindowsSparseDesktopFileStore(Path.Combine(_nodeTempDirectory, "Partials")));
#else
            // 1b. Linux / Cross-platform overrides (uses InMemoryTransportCertificateProvider for OpenSSL and node-scoped PortableDesktopFileStore)
            services.AddSingleton<IDesktopFileStorage>(
                _ => new PortableDesktopFileStore(Path.Combine(_nodeTempDirectory, "Partials")));
#endif
            // 2. Chat and FileTransfer vertical app registration
            services.AddChatApp();
            services.AddFileTransferApp();
            // 3. Node-scoped logger provider routing Percolator logs to multi-sink while suppressing EF Core / Kestrel connection spam
            services.AddLogging(lb =>
            {
                lb.ClearProviders();
                lb.SetMinimumLevel(LogLevel.Trace);
                lb.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
                lb.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
                lb.AddFilter("Microsoft.Extensions.Hosting", LogLevel.Information);
                lb.AddFilter("System.Net.Http", LogLevel.Warning);
                lb.AddProvider(new NodeScopedLoggerProvider(DisplayName, Id, _logSink));
            });
            // 4. Platform & Cross-Host dependencies
            services.AddSingleton<IChannelLockService, KeyedSemaphoreLockService>();
            services.AddSingleton<IHandshakeReplayFilter, MemoryHandshakeReplayFilter>();
            services.AddScoped<IContactRequestCoordinator, ContactRequestCoordinator>();
            services.AddScoped<IRoutingCoordinator, RoutingCoordinator>();
            services.AddScoped<IPayloadSender, OutboundEgressPipeline>();
            services.AddScoped<IGroupKeyDistributionService, GroupKeyDistributionService>();
            services.AddScoped<IOutboundConnectionWorkflow, OutboundConnectionWorkflow>();
            services.AddScoped<IPeerConnectionService>(sp => new PeerConnectionService(
                PublicIdentityId,
                sp.GetRequiredService<ILocalDeviceContext>(),
                sp.GetRequiredService<IPreKeyBundleProvider>(),
                sp.GetRequiredService<IHandshakeInitiator>(),
                sp.GetRequiredService<IChannelRepository>(),
                sp.GetRequiredService<IDateTimeProvider>(),
                sp.GetRequiredService<IPeerMailboxRoutingRepository>(),
                sp.GetRequiredService<IPeerContactRepository>(),
                sp.GetRequiredService<IEventPublisher>(),
                sp.GetRequiredService<IInitialHandshakePayloadProvider>(),
                sp.GetRequiredService<IOutboundConnectionWorkflow>()));
            // 4b. Simulator-only read-model query services (isolated from core application/domain layers)
            services.AddScoped<ISimulatorChatQueryService, SimulatorChatQueryService>();
            services.AddScoped<ISimulatorRatchetQueryService, SimulatorRatchetQueryService>();
            services.AddScoped<IPeerProfileQueryService, PeerProfileQueryService>();
            // 5. Cross-Host Virtual Transport & Ingress Hooks
            services.AddScoped<IInboundConnectionWorkflow, InboundConnectionWorkflow>();
            services.AddScoped<TransportDispatcher>();
            services.AddScoped<ITransportDispatcher>(sp => sp.GetRequiredService<TransportDispatcher>());
            services.AddScoped<RelayDirectoryService>();
            services.AddScoped<IRelayDirectory>(sp => new SigningKeyPinningRelayDirectoryDecorator(
                sp.GetRequiredService<RelayDirectoryService>(),
                _relaySigningKeyPins));
        });
        _host = builder.Build();
        // 1. Create SQLite tables and seed identity/prekey stores BEFORE starting background hosted services
        using (var scope = _host.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<PercolatorDbContext>();
            try
            {
                var creator = dbContext.GetService<IRelationalDatabaseCreator>();
                await creator.CreateTablesAsync(ct);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
            {
                // Idempotent: tables already created in a previous session
            }
            var profileRepo = scope.ServiceProvider.GetRequiredService<IIdentityProfileRepository>();
            var timeProvider = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
            var profileResult = IdentityProfile.Create(PublicIdentityId, DisplayName, IdentityRole.UserPersona, timeProvider);
            if (profileResult.IsSuccess)
            {
                await profileRepo.SaveAsync(profileResult.Value, ct);
            }
            var idKeyStore = scope.ServiceProvider.GetRequiredService<ILocalIdentityKeyStore>();
            await idKeyStore.SaveIdentityKeysAsync(PublicIdentityId, _identityPrivateKey, IdentityPublicKey, ProfileKey, ct);
            var preKeyStore = scope.ServiceProvider.GetRequiredService<IPrivatePreKeyStore>();
            await preKeyStore.StoreSignedPreKeyAsync(PublicIdentityId, DeviceId.Primary, _signedPreKeyPrivate, SignedPreKeyPublic, SignedPreKeySignature, ct);
            PqSignedPreKeyId = await preKeyStore.StorePqSignedPreKeyAsync(PublicIdentityId, DeviceId.Primary, _pqSignedPreKeyPrivate, PqSignedPreKeyPublic, PqSignedPreKeySignature, ct);
        }
        // 2. Populate IActiveIdentitySet before hosted services start so the drain
        // scheduler's first reconciliation sees this persona; bridge IsListening so a
        // paused persona leaves the active set (scheduler cancels its stream).
        var activeIdentities = _host.Services.GetRequiredService<IActiveIdentitySet>();
        if (_isListening.CurrentValue)
        {
            await activeIdentities.AddAsync(PublicIdentityId, ct).ConfigureAwait(false);
        }
        _activeIdentitySubscription = IsListening.Subscribe(listening =>
        {
            if (listening)
            {
                activeIdentities.Add(PublicIdentityId);
            }
            else
            {
                activeIdentities.Remove(PublicIdentityId);
            }
        });
        if (HomeRelay != null)
        {
            await AssignHomeRelayAsync(HomeRelay, ct);
        }
        await _host.StartAsync(ct);
        var ftFilter = _host.Services.GetRequiredService<FileTransferIngressFilter>();
        ftFilter.IsEnabled = _allowFileTransfers;
        // 3a. Publish initial profile (revision 1) and avatar blind blob
        await PublishProfileAsync(advanceRevision: false, ct);
        _logSink.Log(new SimulatorLogEntry(
            DateTimeOffset.UtcNow,
            LogLevel.Information,
            DisplayName,
            Id,
            "HostLifecycle",
            $"Persona host started (Identity: {PublicIdentityId})"));
    }
    public void RotateProfileKey()
    {
        ProfileKey.Dispose();
        if (_host != null)
        {
            // Persist the rotation in the identity key store so GetMailboxTokensAsync and
            // DeliveryToken.DeriveFromProfileKey consumers observe the same key material.
            using var scope = _host.Services.CreateScope();
            ProfileKey = scope.ServiceProvider
                .GetRequiredService<ILocalIdentityKeyStore>()
                .RotateProfileKeyAsync(PublicIdentityId)
                .GetAwaiter().GetResult();
        }
        else
        {
            ProfileKey = ProfileKey.Generate();
        }
        MailboxDeliveryToken.Dispose();
        MailboxDeliveryToken = DeliveryToken.DeriveFromProfileKey(ProfileKey);
    }
    public void UpdateProfile(string newDisplayName, byte[] newIdenticonPng)
    {
        DisplayName = newDisplayName ?? throw new ArgumentNullException(nameof(newDisplayName));
        IdenticonPng = newIdenticonPng ?? throw new ArgumentNullException(nameof(newIdenticonPng));
        RotateProfileKey();
    }
    public Task<DomainResult> PublishProfileAsync(CancellationToken ct)
        => PublishProfileAsync(advanceRevision: false, ct);

    public async Task<DomainResult> PublishProfileAsync(bool advanceRevision = false, CancellationToken ct = default)
    {
        if (_host is null)
        {
            return DomainResult.Failure(new DomainError("HOST_NOT_STARTED", "Persona host is not started."));
        }
        try
        {
            using var scope = _host.Services.CreateScope();
            var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
            var relayEntries = await relayDirectory.ListAsync(ct).ConfigureAwait(false);
            var linkedRelay = relayEntries.FirstOrDefault(e => e.LinkedOwnerIdentityIds.Contains(PublicIdentityId));
            if (linkedRelay == null)
            {
                return DomainResult.Failure(new DomainError("NO_RELAY", "No relay available for profile publication."));
            }

            var provisioner = scope.ServiceProvider.GetRequiredService<IRelayMailboxProvisioner>();
            var mailboxTokens = new MailboxTokenTriad(PublicIdentityId, DeviceId.Primary, MailboxDeliveryToken, MailboxDrainToken, RegistrationId);
            var provisionResult = await provisioner.ProvisionMailboxAsync(
                PublicIdentityId, linkedRelay.RelayIdentityId, linkedRelay.Endpoint, mailboxTokens, ct).ConfigureAwait(false);
            if (provisionResult.IsFailure)
            {
                return DomainResult.Failure(provisionResult.Error);
            }

            var profileSync = scope.ServiceProvider.GetRequiredService<Percolator.Apps.Chat.Features.Profiles.IProfileSyncWorkflow>();
            var publishResult = await profileSync.PublishOwnProfileAsync(
                new Percolator.Apps.Chat.Features.Profiles.PublishOwnProfileCommand(
                    PublicIdentityId,
                    DisplayName,
                    UpdateStatusBio: true,
                    StatusBio: $"Status bio for {DisplayName}",
                    UpdateAvatar: true,
                    AvatarPngBytes: IdenticonPng,
                    AdvanceRevision: advanceRevision),
                ct).ConfigureAwait(false);
            if (publishResult.IsFailure)
            {
                return DomainResult.Failure(publishResult.Error!);
            }

            ProfileRevision = publishResult.Value;

            _logSink.Log(new SimulatorLogEntry(
                DateTimeOffset.UtcNow,
                LogLevel.Information,
                DisplayName,
                Id,
                "ProfileSync",
                $"Published profile revision {ProfileRevision} to {linkedRelay.Endpoint.ToUri()}"));
            return DomainResult.Success();
        }
        /*
            using var scope = _host.Services.CreateScope();
            var cryptoService = scope.ServiceProvider.GetRequiredService<IBlobCryptoService>();
            var blobClient = scope.ServiceProvider.GetRequiredService<IRelayBlobClient>();
            var profileManager = scope.ServiceProvider.GetRequiredService<IProfileManager>();
            var cryptoEngine = scope.ServiceProvider.GetRequiredService<ICryptoEngine>();
            var profileDeliveryClient = scope.ServiceProvider.GetRequiredService<IProfileDeliveryClient>();
            var timeProvider = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
            var identityProfileRepo = scope.ServiceProvider.GetRequiredService<IIdentityProfileRepository>();
            var domainIdentityProfile = await identityProfileRepo.GetByIdAsync(PublicIdentityId, ct).ConfigureAwait(false);
            if (domainIdentityProfile is not null && domainIdentityProfile.ProfileRevision < ProfileRevision)
            {
                while (domainIdentityProfile.ProfileRevision < ProfileRevision)
                {
                    domainIdentityProfile.AdvanceProfileRevision();
                }
                await identityProfileRepo.SaveAsync(domainIdentityProfile, ct).ConfigureAwait(false);
            }
            // 1. Encrypt persona's 64x64 Identicon PNG via IBlobCryptoService
            using var pngStream = new MemoryStream(IdenticonPng);
            var encAvatarResult = await cryptoService.EncryptAndPackageAsync(pngStream, "image/png", ct).ConfigureAwait(false);
            if (!encAvatarResult.IsSuccess)
            {
                return DomainResult.Failure(encAvatarResult.Error!);
            }
            var avatarPkg = encAvatarResult.Value;
            var avatarBlobId = BlobId.FromSha256(avatarPkg.CiphertextSha256);
            // Determine target upload endpoint from the relay directory — the same source of
            // truth the drain scheduler uses. (Legacy HomeRelay is never assigned in the
            // directory-based linking flow, so it cannot be relied on here.)
            var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
            var relayEntries = await relayDirectory.ListAsync(ct).ConfigureAwait(false);
            var linkedRelay = relayEntries.FirstOrDefault(e => e.LinkedOwnerIdentityIds.Contains(PublicIdentityId));
            if (linkedRelay == null)
            {
                return DomainResult.Failure(new DomainError("NO_RELAY", "No relay available for blob upload."));
            }

            var targetRelayUri = linkedRelay.Endpoint.ToUri();
            // 2. Provision mailbox first so UploadFormToken issuance succeeds
            var provisioner = scope.ServiceProvider.GetRequiredService<IRelayMailboxProvisioner>();
            var mailboxTokens = new MailboxTokenTriad(PublicIdentityId, DeviceId.Primary, MailboxDeliveryToken, MailboxDrainToken, RegistrationId);
            var provisionResult = await provisioner.ProvisionMailboxAsync(
                PublicIdentityId, linkedRelay.RelayIdentityId, linkedRelay.Endpoint, mailboxTokens, ct).ConfigureAwait(false);
            if (provisionResult.IsFailure)
            {
                return DomainResult.Failure(provisionResult.Error);
            }

            // 2b. Request presigned UploadFormToken and upload avatar blind blob via IRelayBlobClient
            var uploadFormClient = scope.ServiceProvider.GetRequiredService<IUploadFormClient>();
            var uploadFormRes = await uploadFormClient.GetUploadFormAsync(
                linkedRelay.Endpoint,
                new RelayDeviceAccountId(PublicIdentityId, DeviceId.Primary),
                MailboxDrainToken,
                Math.Max(avatarPkg.CiphertextSize, 1040L),
                ct).ConfigureAwait(false);
            if (uploadFormRes.IsFailure)
            {
                return DomainResult.Failure(uploadFormRes.Error!);
            }

            var uploadBlobResult = await blobClient.UploadBlobAsync(
                targetRelayUri,
                avatarBlobId,
                avatarPkg.CiphertextStream,
                ChannelId.New(),
                uploadFormRes.Value!,
                ct: ct).ConfigureAwait(false);
            if (!uploadBlobResult.IsSuccess)
            {
                return DomainResult.Failure(uploadBlobResult.Error!);
            }
            var avatarRef = new BlobReference
            {
                Id = avatarBlobId,
                CiphertextSha256 = avatarPkg.CiphertextSha256,
                EncryptionKey = avatarPkg.EncryptionKey,
                BaseNonce = avatarPkg.BaseNonce,
                PlaintextSizeBytes = avatarPkg.PlaintextSize,
                CiphertextSizeBytes = avatarPkg.CiphertextSize,
                MimeType = "image/png",
                ExpiresAtUtc = timeProvider.UtcNow.AddDays(30),
                StorageMode = BlobStorageMode.PublicRelayBlob,
                RelayEndpointUri = targetRelayUri.ToString()
            };
            // 3. Encrypt ProfileMetadata into 1040-byte padded block via IProfileManager
            var metadata = new ProfileMetadata(
                DisplayName,
                IdenticonPng,
                $"Status bio for {DisplayName}",
                ProfileRevision,
                avatarRef);
            var encProfileResult = profileManager.EncryptProfile(metadata, ProfileKey, cryptoEngine);
            if (!encProfileResult.IsSuccess)
            {
                return DomainResult.Failure(encProfileResult.Error!);
            }
            var profilePkg = encProfileResult.Value;
            var locator = BlindedProfileLocator.Derive(IdentityPublicKey, ProfileKey, cryptoEngine);
            var writeToken = ProfileWriteToken.Derive(_identityPrivateKey, ProfileKey, cryptoEngine);
            // 4. Request a fresh single-use UploadFormToken and upload profile via IProfileDeliveryClient
            var profileUploadFormRes = await uploadFormClient.GetUploadFormAsync(
                linkedRelay.Endpoint,
                new RelayDeviceAccountId(PublicIdentityId, DeviceId.Primary),
                MailboxDrainToken,
                Math.Max(profilePkg.Ciphertext.Length + 64L, 2048L),
                ct).ConfigureAwait(false);
            if (profileUploadFormRes.IsFailure)
            {
                return DomainResult.Failure(profileUploadFormRes.Error!);
            }

            var uploadProfileResult = await profileDeliveryClient.UploadProfileAsync(
                targetRelayUri,
                locator,
                writeToken,
                profileUploadFormRes.Value!,
                profilePkg,
                ProfileRevision,
                timeProvider.UtcNow.AddDays(30),
                ct).ConfigureAwait(false);
            if (!uploadProfileResult.IsSuccess)
            {
                return DomainResult.Failure(uploadProfileResult.Error!);
            }
            // Also save locally in IRelayProfileRepository for direct P2P queries
            var localProfileRepo = scope.ServiceProvider.GetRequiredService<IRelayProfileRepository>();
            var localSlot = RelayHostedProfileSlot.Create(locator, writeToken, profilePkg, ProfileRevision, timeProvider.UtcNow.AddDays(30));
            if (localSlot.IsSuccess)
            {
                await localProfileRepo.SaveSlotAsync(localSlot.Value!, ct).ConfigureAwait(false);
            }
            // And update local identity profile
            var idProfileRepo = scope.ServiceProvider.GetRequiredService<IIdentityProfileRepository>();
            var identityProfile = IdentityProfile.Create(PublicIdentityId, DisplayName, IdentityRole.UserPersona, timeProvider);
            if (identityProfile.IsSuccess)
            {
                await idProfileRepo.SaveAsync(identityProfile.Value!, ct).ConfigureAwait(false);
            }
            _logSink.Log(new SimulatorLogEntry(
                DateTimeOffset.UtcNow,
                LogLevel.Information,
                DisplayName,
                Id,
                "ProfileSync",
                $"Published profile revision {ProfileRevision} with locator {Convert.ToHexString(locator.Span)[..8]} and avatar blob {avatarBlobId} to {targetRelayUri}"));
            return DomainResult.Success();
        }
        */
        catch (Exception ex)
        {
            _logSink.Log(new SimulatorLogEntry(
                DateTimeOffset.UtcNow,
                LogLevel.Error,
                DisplayName,
                Id,
                "ProfileSync",
                $"Failed to publish profile: {ex.Message}"));
            return DomainResult.Failure(new DomainError("PROFILE_PUBLISH_FAILED", ex.Message));
        }
    }
    public PreKeyBundle CreatePreKeyBundle(uint? oneTimeKeyId = null)
    {
        return new PreKeyBundle(
            DeviceId.Primary,
            RegistrationId,
            IdentityPublicKey,
            SignedPreKeyPublic,
            SignedPreKeySignature,
            SignedPreKeyId.First,
            PqSignedPreKeyId,
            PqSignedPreKeyPublic,
            PqSignedPreKeySignature,
            OneTimePreKey: null,
            OneTimePreKeyId: 0);
    }
    public async Task<int> DrainMailboxAsync(CancellationToken ct = default)
    {
        if (!_isListening.CurrentValue || HomeRelay == null || _host == null || _disposed)
        {
            return 0;
        }
        try
        {
            await _drainGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return 0;
        }
        try
        {
            if (!_isListening.CurrentValue || HomeRelay == null || _host == null || _disposed)
            {
                return 0;
            }
            using var scope = _host.Services.CreateScope();
            var scheduler = scope.ServiceProvider.GetRequiredService<DrainScheduler>();
            var store = scope.ServiceProvider.GetRequiredService<IPendingIngressStore>();
            var relayEndpoint = RelayEndpoint.FromHostAndPort(HomeRelay.BoundEndpoint.Host, HomeRelay.BoundPort);
            var target = new MailboxDrainTarget(PublicIdentityId, HomeRelay.RelayIdentityId, relayEndpoint);

            // The DRAIN-06 scheduler stream owns the relay queue AND the pending-ingress
            // spool: this is a drain-completion wait, purely observational — any
            // ProcessPersistedAsync call here would race the stream's in-flight
            // ReceiveAsync on the same row and double-process it (SKIPPED_KEY_NOT_FOUND
            // + AssertZeroErrors failures). Wait until the session is established and
            // the spool is empty and stable, then flush the outbox (ingress processing
            // can queue replies) and refresh views.
            var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
            var stableSince = DateTimeOffset.MinValue;
            while (!ct.IsCancellationRequested)
            {
                var pending = await store.ListByOwnerAsync(PublicIdentityId, ct).ConfigureAwait(false);
                if (pending.Count == 0 && scheduler.HasEstablishedSession(target))
                {
                    if (stableSince == DateTimeOffset.MinValue)
                    {
                        stableSince = DateTimeOffset.UtcNow;
                    }
                    else if (DateTimeOffset.UtcNow - stableSince >= TimeSpan.FromMilliseconds(200))
                    {
                        break;
                    }
                }
                else
                {
                    stableSince = DateTimeOffset.MinValue;
                }

                if (DateTimeOffset.UtcNow > deadline)
                {
                    break;
                }
                await Task.Delay(25, ct).ConfigureAwait(false);
            }

            return 0;
        }
        catch (ObjectDisposedException) when (_disposed)
        {
            return 0;
        }
        catch (Exception ex)
        {
            _logSink.Log(new SimulatorLogEntry(
                DateTimeOffset.UtcNow,
                LogLevel.Error,
                DisplayName,
                Id,
                "MailboxDrain",
                $"Exception draining relay mailbox: {ex.Message}",
                ex.ToString()));
            return 0;
        }
        finally
        {
            try
            {
                _drainGate.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
    public async ValueTask<DomainResult> IngestGroupBroadcastAsync(byte[] framedPayload, CancellationToken ct = default)
    {
        if (!_isListening.CurrentValue || _host == null || _disposed)
        {
            return DomainResult.Failure(new DomainError("HOST_INACTIVE", "Persona host is not listening or disposed."));
        }
        using var scope = _host.Services.CreateScope();
        var unwrapper = scope.ServiceProvider.GetRequiredService<ISealedEnvelopeUnwrapper>();
        var ingress = scope.ServiceProvider.GetRequiredService<IInboundIngressPipeline>();
        var mailboxEnvelope = new MailboxEnvelope(
            EnvelopeId.New(),
            new RelayDeviceAccountId(PublicIdentityId, DeviceId.Primary),
            framedPayload,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddDays(7));
        var unwrapEndpoint = HomeRelay?.Endpoint ?? RelayEndpoint.FromHostAndPort("127.0.0.1", 1);
        var unwrapResult = unwrapper.Unwrap(mailboxEnvelope, PublicIdentityId, unwrapEndpoint);
        if (unwrapResult.IsFailure)
        {
            _logSink.Log(new SimulatorLogEntry(
                DateTimeOffset.UtcNow,
                LogLevel.Warning,
                DisplayName,
                Id,
                "GroupIngress",
                $"Group broadcast unwrap failed: {unwrapResult.Error.Code} - {unwrapResult.Error.Description}"));
            return DomainResult.Failure(unwrapResult.Error);
        }
        var ingressResult = await ingress.ProcessInboundAsync(unwrapResult.Value!, ct);
        if (ingressResult.IsFailure)
        {
            var logLevel = ingressResult.Error.Code == "EXPIRED_OR_DUPLICATE_MESSAGE"
                ? LogLevel.Debug
                : LogLevel.Warning;
            _logSink.Log(new SimulatorLogEntry(
                DateTimeOffset.UtcNow,
                logLevel,
                DisplayName,
                Id,
                "GroupIngress",
                $"Group broadcast ingress failed: {ingressResult.Error.Code} - {ingressResult.Error.Description}"));
            return DomainResult.Failure(ingressResult.Error);
        }
        return DomainResult.Success();
    }
    public async Task AssignHomeRelayAsync(ISimulatedRelayHost relay, CancellationToken ct = default)
    {
        HomeRelay = relay;
        if (_host is null)
        {
            return;
        }

        using var scope = _host.Services.CreateScope();
        var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
        var relayEndpoint = RelayEndpoint.FromHostAndPort(relay.BoundEndpoint.Host, relay.BoundPort);
        // Skip registration when the relay is already known; the registration alone
        // carries no bindings, so LinkIdentityAsync is always the goal.
        var entries = await relayDirectory.ListAsync(ct).ConfigureAwait(false);
        PinRelaySigningKey(relayEndpoint, relay.RelaySigningPublicKey);
        if (entries.All(e => e.RelayIdentityId != relay.RelayIdentityId))
        {
            await relayDirectory.RegisterRemoteRelayAsync(relay.RelayIdentityId, relayEndpoint, ct: ct).ConfigureAwait(false);
        }
        await relayDirectory.LinkIdentityAsync(
            relay.RelayIdentityId, PublicIdentityId, DeviceId.Primary, MailboxDrainToken, ct).ConfigureAwait(false);
    }
    public Task StopDrainAsync(CancellationToken ct = default) => SetListeningAsync(false, ct);
    public Task ResumeDrainAsync(CancellationToken ct = default) => SetListeningAsync(true, ct);

    public async Task SetListeningAsync(bool isListening, CancellationToken ct = default)
    {
        await _listeningGate.WaitAsync(ct).ConfigureAwait(false);
        if (_disposed)
        {
            return;
        }
        try
        {
            _isListening.Value = isListening;
            if (isListening)
            {
                if (_host is not null && _host.Services.GetService<IActiveIdentitySet>() is { } activeSet)
                {
                    await activeSet.AddAsync(PublicIdentityId, ct).ConfigureAwait(false);
                }
                if (HomeRelay != null)
                {
                    await DrainMailboxAsync(ct).ConfigureAwait(false);
                }
                _logSink.Log(new SimulatorLogEntry(
                    DateTimeOffset.UtcNow,
                    LogLevel.Information,
                    DisplayName,
                    Id,
                    "HostLifecycle",
                    "Mailbox drain resumed (Listening)."));
            }
            else
            {
                if (_host is not null && _host.Services.GetService<IActiveIdentitySet>() is { } activeSet)
                {
                    await activeSet.RemoveAsync(PublicIdentityId, ct).ConfigureAwait(false);
                }
                _logSink.Log(new SimulatorLogEntry(
                    DateTimeOffset.UtcNow,
                    LogLevel.Information,
                    DisplayName,
                    Id,
                    "HostLifecycle",
                    "Mailbox drain paused (Offline)."));
            }
        }
        finally
        {
            try
            {
                _listeningGate.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public async ValueTask StopAsync(CancellationToken ct = default)
    {
        _activeIdentitySubscription?.Dispose();
        _activeIdentitySubscription = null;
        if (_host is not null && _host.Services.GetService<IActiveIdentitySet>() is { } activeSet)
        {
            await activeSet.RemoveAsync(PublicIdentityId, ct).ConfigureAwait(false);
        }
        _relayQueueSubscription?.Dispose();
        _relayQueueSubscription = null;
        if (_host is not null)
        {
            await _host.StopAsync(ct);
        }
        _logSink.Log(new SimulatorLogEntry(
            DateTimeOffset.UtcNow,
            LogLevel.Information,
            DisplayName,
            Id,
            "HostLifecycle",
            "Persona host stopped."));
    }

    private sealed class SigningKeyPinningRelayDirectoryDecorator : IRelayDirectory
    {
        private readonly IRelayDirectory _inner;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IdentityKey> _pins;

        public SigningKeyPinningRelayDirectoryDecorator(
            IRelayDirectory inner,
            System.Collections.Concurrent.ConcurrentDictionary<string, IdentityKey> pins)
        {
            _inner = inner;
            _pins = pins;
        }

        private RelayDirectoryEntry Enrich(RelayDirectoryEntry entry) =>
            entry.RelaySigningPublicKey == null && _pins.TryGetValue(entry.Endpoint.Value, out var key)
                ? entry with { RelaySigningPublicKey = key }
                : entry;

        public async Task<System.Collections.Generic.IReadOnlyList<RelayDirectoryEntry>> ListAsync(CancellationToken ct = default)
        {
            var list = await _inner.ListAsync(ct).ConfigureAwait(false);
            return list.Select(Enrich).ToList();
        }

        public Task<DomainResult<RelayDirectoryEntry>> CreateLocalRelayHostAsync(
            PublicIdentityId relayIdentityId, string displayName, RelayEndpoint endpoint,
            System.Collections.Generic.IEnumerable<PublicIdentityId> initialLinkedOwnerIds, CancellationToken ct = default) =>
            _inner.CreateLocalRelayHostAsync(relayIdentityId, displayName, endpoint, initialLinkedOwnerIds, ct);

        public Task<DomainResult<RelayDirectoryEntry>> RegisterRemoteRelayAsync(
            PublicIdentityId relayIdentityId, RelayEndpoint endpoint, CertificatePin? pinnedCertificate = null, CancellationToken ct = default) =>
            _inner.RegisterRemoteRelayAsync(relayIdentityId, endpoint, pinnedCertificate, ct);

        public Task<DomainResult<Percolator.Domain.Delivery.Model.RelayMailboxBinding>> LinkIdentityAsync(
            PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, DrainToken? drainToken = null, CancellationToken ct = default) =>
            _inner.LinkIdentityAsync(relayIdentityId, ownerIdentityId, deviceId, drainToken, ct);

        public Task<DomainResult> UnlinkIdentityAsync(
            PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, CancellationToken ct = default) =>
            _inner.UnlinkIdentityAsync(relayIdentityId, ownerIdentityId, deviceId, ct);

        public Task<DomainResult> SetMailboxBindingStatusAsync(
            PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, RelayBindingStatus status, CancellationToken ct = default) =>
            _inner.SetMailboxBindingStatusAsync(relayIdentityId, ownerIdentityId, deviceId, status, ct);

        public Task<DomainResult<MailboxTokenTriad>> GetMailboxTokensAsync(
            PublicIdentityId ownerIdentityId, DeviceId deviceId, PublicIdentityId relayIdentityId, CancellationToken ct = default) =>
            _inner.GetMailboxTokensAsync(ownerIdentityId, deviceId, relayIdentityId, ct);

        public Task<DomainResult> EnsureMailboxProvisionedAsync(
            PublicIdentityId relayIdentityId, PublicIdentityId ownerIdentityId, DeviceId deviceId, CancellationToken ct = default) =>
            _inner.EnsureMailboxProvisionedAsync(relayIdentityId, ownerIdentityId, deviceId, ct);

        public Task<DomainResult> ProvisionLinkedMailboxesAsync(
            PublicIdentityId ownerIdentityId, CancellationToken ct = default) =>
            _inner.ProvisionLinkedMailboxesAsync(ownerIdentityId, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync();
        _host?.Dispose();
        _listeningGate.Dispose();
        _drainGate.Dispose();
        _masterKeyHandle.Dispose();
        _isListening.Dispose();
        _identityPrivateKey.Dispose();
        _signedPreKeyPrivate.Dispose();
        _pqSignedPreKeyPrivate.Dispose();
        ProfileKey.Dispose();
        MailboxDeliveryToken.Dispose();
        MailboxDrainToken.Dispose();
        try
        {
            if (Directory.Exists(_nodeTempDirectory))
            {
                Directory.Delete(_nodeTempDirectory, recursive: true);
            }
        }
        catch
        {
            // Best-effort temporary directory cleanup on node disposal
        }
    }
}
