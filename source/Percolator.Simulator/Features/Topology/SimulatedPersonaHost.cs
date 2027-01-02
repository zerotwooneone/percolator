using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Percolator.Application.Connections;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Egress;
using Percolator.Application.Handshake;
using Percolator.Application.Identities;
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
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.DependencyInjection;
using Percolator.Infrastructure.Plugins.FileTransfer;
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
    private readonly IProtocolTelemetrySink? _telemetrySink;
    private readonly INetworkControlPolicyProvider? _chaosPolicy;
    private IHost? _host;
    private IDisposable? _relayQueueSubscription;
    private IDisposable? _activeIdentitySubscription;
    private bool _disposed;
    public SimulatedNodeId Id { get; }
    public string DisplayName { get; private set; }
    public byte[] IdenticonPng { get; private set; }
    public ReadOnlyReactiveProperty<bool> IsListening => _isListening;
    public PublicIdentityId PublicIdentityId { get; }
    public IdentityKey IdentityPublicKey { get; private set; } = null!;

    public uint ProfileRevision { get; private set; } = 1;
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
        PublicIdentityId = Domain.Identities.PublicIdentityId.New();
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
            services.AddScoped<Percolator.Application.Identities.IPersonaProvisioningService,
                Percolator.Application.Identities.PersonaProvisioningService>();
            services.AddScoped<Percolator.Application.Delivery.IRelayLinkWorkflow,
                Percolator.Application.Delivery.RelayLinkWorkflow>();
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
                sp.GetRequiredService<IOutboundConnectionWorkflow>(),
                sp.GetRequiredService<IRelayDirectory>()));
            // 4b. Simulator-only read-model query services (isolated from core application/domain layers)
            services.AddSingleton<IPeerProfileQueryService, PeerProfileQueryService>();
            services.AddScoped<IPeerAvatarQueryService, PeerAvatarQueryService>();
            services.AddScoped<Percolator.Apps.Chat.Features.Introductions.IPeerIntroductionConsentQueryService,
                Percolator.Apps.Chat.Features.Introductions.PeerIntroductionConsentQueryService>();
            // 5. Cross-Host Virtual Transport & Ingress Hooks
            services.AddScoped<IInboundConnectionWorkflow, InboundConnectionWorkflow>();
        });
        _host = builder.Build();
        // 1. Apply the vault schema and provision identity/prekey stores through the shared
        //    provisioning service BEFORE starting background hosted services.
        using (var scope = _host.Services.CreateScope())
        {
            var migrateResult = await scope.ServiceProvider.GetRequiredService<IDatabaseMigrator>()
                .MigrateAsync(_masterKeyHandle, ct).ConfigureAwait(false);
            if (migrateResult.IsFailure)
            {
                throw new InvalidOperationException($"Persona vault migration failed: {migrateResult.Error.Code} - {migrateResult.Error.Description}");
            }

            var provisioned = await scope.ServiceProvider.GetRequiredService<IPersonaProvisioningService>()
                .ProvisionUserPersonaAsync(PublicIdentityId, DisplayName, DeviceId.Primary, ct).ConfigureAwait(false);
            if (provisioned.IsFailure)
            {
                throw new InvalidOperationException($"Persona provisioning failed: {provisioned.Error.Code} - {provisioned.Error.Description}");
            }
            IdentityPublicKey = provisioned.Value!.IdentityPublicKey;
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
        await _host.StartAsync(ct);
        var ftFilter = _host.Services.GetRequiredService<FileTransferIngressFilter>();
        ftFilter.IsEnabled = _allowFileTransfers;
        // 3a. Publish initial profile (revision 1) and avatar blind blob
        var pubRes = await PublishProfileAsync(advanceRevision: false, ct);
        if (pubRes.IsFailure && pubRes.Error.Code != "NO_RELAY")
        {
            _logSink.Log(new SimulatorLogEntry(
                DateTimeOffset.UtcNow,
                LogLevel.Warning,
                DisplayName,
                Id,
                "HostLifecycle",
                $"Initial profile publish failed: {pubRes.Error.Code} - {pubRes.Error.Description}"));
        }
        _logSink.Log(new SimulatorLogEntry(
            DateTimeOffset.UtcNow,
            LogLevel.Information,
            DisplayName,
            Id,
            "HostLifecycle",
            $"Persona host started (Identity: {PublicIdentityId})"));
    }
    public async Task<DomainResult> RerollIdentityProfileAsync(string newDisplayName, byte[] newIdenticonPng, CancellationToken ct = default)
    {
        DisplayName = newDisplayName ?? throw new ArgumentNullException(nameof(newDisplayName));
        IdenticonPng = newIdenticonPng ?? throw new ArgumentNullException(nameof(newIdenticonPng));
        if (_host is not null)
        {
            using var scope = _host.Services.CreateScope();
            await scope.ServiceProvider
                .GetRequiredService<ILocalIdentityKeyStore>()
                .RotateProfileKeyAsync(PublicIdentityId, ct)
                .ConfigureAwait(false);
        }
        return await PublishProfileAsync(advanceRevision: true, ct).ConfigureAwait(false);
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
            var linkedRelays = relayEntries.Where(e => e.LinkedOwnerIdentityIds.Contains(PublicIdentityId)).ToArray();
            if (linkedRelays.Length == 0)
            {
                return DomainResult.Failure(new DomainError("NO_RELAY", "No relay available for profile publication."));
            }

            foreach (var relay in linkedRelays)
            {
                var provisionResult = await relayDirectory.EnsureMailboxProvisionedAsync(
                    relay.RelayIdentityId, PublicIdentityId, DeviceId.Primary, ct).ConfigureAwait(false);
                if (provisionResult.IsFailure)
                {
                    return DomainResult.Failure(provisionResult.Error);
                }
            }

            var profileSync = scope.ServiceProvider.GetRequiredService<Percolator.Apps.Chat.Features.Profiles.IProfileSyncWorkflow>();
            var publishResult = await profileSync.PublishOwnProfileAsync(
                new Percolator.Apps.Chat.Features.Profiles.PublishOwnProfileCommand(
                    PublicIdentityId,
                    DisplayName,
                    UpdateStatusBio: true,
                    StatusBio: StatusBio.Create($"Status bio for {DisplayName}").Value,
                    UpdateAvatar: true,
                    Avatar: AvatarPng.FromBytes(IdenticonPng),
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
                $"Published profile revision {ProfileRevision} to {linkedRelays.Length} linked relay(s)"));
            return DomainResult.Success();
        }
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
    public async Task<int> DrainMailboxAsync(CancellationToken ct = default)
    {
        if (!_isListening.CurrentValue || _host == null || _disposed)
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
            if (!_isListening.CurrentValue || _host == null || _disposed)
            {
                return 0;
            }
            using var scope = _host.Services.CreateScope();
            var scheduler = scope.ServiceProvider.GetRequiredService<DrainScheduler>();
            var store = scope.ServiceProvider.GetRequiredService<IPendingIngressStore>();
            var localDeviceId = scope.ServiceProvider.GetRequiredService<ILocalDeviceContext>().LocalDeviceId;
            var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();
            var entries = await relayDirectory.ListAsync(ct).ConfigureAwait(false);
            var activeRelays = entries.Where(e => e.EnabledOwnerIdentityIds.Contains(PublicIdentityId)).ToArray();
            if (activeRelays.Length == 0)
            {
                return 0;
            }
            var targets = activeRelays
                .Select(e => new MailboxDrainTarget(PublicIdentityId, e.RelayIdentityId, e.Endpoint))
                .ToArray();

            // The DRAIN-06 scheduler stream owns the relay queue AND the pending-ingress
            // spool: this is a drain-completion wait, purely observational — any
            // ProcessPersistedAsync call here would race the stream's in-flight
            // ReceiveAsync on the same row and double-process it (SKIPPED_KEY_NOT_FOUND
            // + AssertZeroErrors failures). Wait until every linked relay's session is
            // established and its spool is empty and stable, then flush the outbox
            // (ingress processing can queue replies) and refresh views.
            var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
            var stableSince = DateTimeOffset.MinValue;
            while (!ct.IsCancellationRequested)
            {
                var allDrained = true;
                foreach (var target in targets)
                {
                    var pending = await store.ListByTargetAsync(PublicIdentityId, target.RelayIdentityId, localDeviceId, ct).ConfigureAwait(false);
                    if (pending.Count != 0 || !scheduler.HasEstablishedSession(target))
                    {
                        allDrained = false;
                        break;
                    }
                }

                if (allDrained)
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
    public void RegisterEventSubscriptions(Action<IEventSubscriber> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        if (_host is null)
        {
            throw new InvalidOperationException("Host not started.");
        }
        var subscriber = _host.Services.GetService<IEventSubscriber>();
        if (subscriber != null)
        {
            configure(subscriber);
        }
    }

    public async Task<TResult> ExecuteScopedAsync<TResult>(Func<ISimulatorScopedPorts, Task<TResult>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_host is null)
        {
            throw new InvalidOperationException("Host not started.");
        }
        using var scope = _host.Services.CreateScope();
        return await action(new SimulatorScopedPorts(scope.ServiceProvider)).ConfigureAwait(false);
    }

    private sealed class SimulatorScopedPorts : ISimulatorScopedPorts
    {
        private readonly IServiceProvider _provider;

        public SimulatorScopedPorts(IServiceProvider provider)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        }

        public T Resolve<T>() where T : class
        {
            ValidateDrivingOrQueryPort(typeof(T));
            return _provider.GetRequiredService<T>();
        }
    }

    internal static void ValidateDrivingOrQueryPort(Type t)
    {
        // The facade may resolve only driving ports (workflows, services, codecs,
        // providers) and CQRS query services. Driven persistence ports (repositories),
        // secret-bearing stores (key stores, pre-key stores, ingress envelope stores),
        // the ingress pipeline, and Infrastructure internals are host-private.
        if (t == typeof(IServiceProvider)
            || t == typeof(IServiceScopeFactory)
            || t == typeof(IInboundIngressPipeline)
            || t == typeof(ISealedEnvelopeUnwrapper)
            || t.Name.EndsWith("Repository", StringComparison.Ordinal)
            || t.Name.EndsWith("KeyStore", StringComparison.Ordinal)
            || t.Name.EndsWith("PreKeyStore", StringComparison.Ordinal)
            || t.Name.EndsWith("IngressStore", StringComparison.Ordinal)
            || t.Namespace?.StartsWith("Percolator.Infrastructure", StringComparison.Ordinal) == true)
        {
            throw new InvalidOperationException($"Type '{t.FullName}' is forbidden outside host internals.");
        }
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
                await DrainMailboxAsync(ct).ConfigureAwait(false);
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
