// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Ports;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Desktop.Common.Storage;
using Percolator.Desktop.Common.Threading;
using Percolator.Desktop.Features.Startup.Models;
using Percolator.Desktop.Features.Startup.Services;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Delivery.Ports;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// Default <see cref="IExchangeDirectory"/>: resolved from the authenticated session
/// container, so the vault's relay directory and transport arrive as constructor
/// dependencies. Gate-time link, unlink, and create operations are pure vault writes —
/// zero wire traffic ([DEP-DESKTOP-PRE-ACTIVATION-STEALTH]). Launch-time operations
/// (endpoint start, mailbox provisioning) are the only calls that can reach the network.
/// </summary>
public sealed class ExchangeDirectoryService : IExchangeDirectory
{
    /// <summary>Default preferred port for self-hosted exchanges (in the canonical Percolator port range 5100–5199 per DEC-CANONICAL-PORT-RANGE).</summary>
    public const int DefaultPreferredPort = 5100;

    private const string SelfHostedBindHost = "127.0.0.1";

    private readonly IRelayDirectory _directory;
    private readonly IIdentityProfileRepository _profiles;
    private readonly IRelayMailboxCapabilityStore _capabilities;
    private readonly IPeerTransportServer _transport;
    private readonly IDesktopSettingsRepository _settings;
    private readonly IPreKeyMaintenanceService _preKeyMaintenance;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ISelfHostedRelayIdentityContext _selfHostedRelay;
    private readonly IRelayDeletionWorkflow _relayDeletionWorkflow;
    private readonly IExchangeLaunchSelectionStore _selectionStore;
    private readonly ILogger<ExchangeDirectoryService> _logger;

    public ExchangeDirectoryService(
        IRelayDirectory directory,
        IIdentityProfileRepository profiles,
        IRelayMailboxCapabilityStore capabilities,
        IPeerTransportServer transport,
        IDesktopSettingsRepository settings,
        IPreKeyMaintenanceService preKeyMaintenance,
        IServiceScopeFactory scopeFactory,
        ISelfHostedRelayIdentityContext selfHostedRelay,
        IRelayDeletionWorkflow relayDeletionWorkflow,
        IExchangeLaunchSelectionStore selectionStore,
        ILogger<ExchangeDirectoryService> logger)
    {
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _preKeyMaintenance = preKeyMaintenance ?? throw new ArgumentNullException(nameof(preKeyMaintenance));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _selfHostedRelay = selfHostedRelay ?? throw new ArgumentNullException(nameof(selfHostedRelay));
        _relayDeletionWorkflow = relayDeletionWorkflow ?? throw new ArgumentNullException(nameof(relayDeletionWorkflow));
        _selectionStore = selectionStore ?? throw new ArgumentNullException(nameof(selectionStore));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<IReadOnlyList<ExchangeDirectoryEntry>> ListAsync(
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(ListCoreAsync, ct);

    private async Task<IReadOnlyList<ExchangeDirectoryEntry>> ListCoreAsync(
        CancellationToken ct)
    {
        var relays = await _directory.ListAsync(ct).ConfigureAwait(false);
        var settings = (await _settings.GetAllAsync(ct).ConfigureAwait(false))
            .ToDictionary(s => s.IdentityId, s => s.Settings);

        return relays.Select(r => ToEntry(r, settings)).ToList();
    }

    public Task<ExchangeDirectoryEntry> CreateSelfHostedAsync(
        string displayName,
        int preferredPort,
        IReadOnlyList<PublicIdentityId> initialLinkedPersonaIds,
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => CreateSelfHostedCoreAsync(displayName, preferredPort, initialLinkedPersonaIds, t), ct);

    private async Task<ExchangeDirectoryEntry> CreateSelfHostedCoreAsync(
        string displayName,
        int preferredPort,
        IReadOnlyList<PublicIdentityId> initialLinkedPersonaIds,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(initialLinkedPersonaIds);

        var trimmed = (displayName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Display name cannot be whitespace.", nameof(displayName));
        }

        var endpoint = RelayEndpoint.FromHostAndPort(SelfHostedBindHost, preferredPort);

        var result = await _directory
            .CreateLocalRelayHostAsync(trimmed, endpoint, initialLinkedPersonaIds, ct)
            .ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error.Description);
        }

        // Reuse the per-identity settings row to persist the launch port preference —
        // the returned id is the canonical RelayIdentityId derived from the generated
        // signing key (relay ids are drawn from the same space as persona ids, so there
        // is no collision).
        var relayIdentityId = result.Value!.RelayIdentityId;
        var existing = await _settings.GetAsync(relayIdentityId.Value, ct).ConfigureAwait(false);
        var order = existing?.SidebarOrder
            ?? (await _settings.GetAllAsync(ct).ConfigureAwait(false)).Count;
        await _settings.SaveAsync(
            relayIdentityId.Value,
            new IdentityLaunchSettings(preferredPort, null, false, order),
            ct).ConfigureAwait(false);

        return ToEntry(result.Value!, new Dictionary<PublicIdentityId, IdentityLaunchSettings>());
    }

    public Task<ExchangeDirectoryEntry> RegisterRemoteAsync(
        string endpoint,
        Percolator.Domain.Identities.ValueObjects.IdentityKey relaySigningPublicKey,
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => RegisterRemoteCoreAsync(endpoint, relaySigningPublicKey, t), ct);

    private async Task<ExchangeDirectoryEntry> RegisterRemoteCoreAsync(
        string endpoint,
        Percolator.Domain.Identities.ValueObjects.IdentityKey relaySigningPublicKey,
        CancellationToken ct)
    {
        var endpointResult = RelayEndpoint.Create(endpoint);
        if (endpointResult.IsFailure)
        {
            throw new ArgumentException(endpointResult.Error.Description, nameof(endpoint));
        }

        var result = await _directory
            .RegisterRemoteRelayAsync(endpointResult.Value!, relaySigningPublicKey, ct: ct)
            .ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error.Description);
        }

        return ToEntry(result.Value!, new Dictionary<PublicIdentityId, IdentityLaunchSettings>());
    }

    public Task<DomainResult> UpdateSelfHostedProfileAsync(
        PublicIdentityId relayIdentityId,
        string displayName,
        int preferredPort,
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => UpdateSelfHostedProfileCoreAsync(relayIdentityId, displayName, preferredPort, t), ct);

    private async Task<DomainResult> UpdateSelfHostedProfileCoreAsync(
        PublicIdentityId relayIdentityId,
        string displayName,
        int preferredPort,
        CancellationToken ct)
    {
        var trimmed = (displayName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_DISPLAY_NAME", "Display name cannot be whitespace."));
        }

        var existing = await _profiles.GetByIdAsync(relayIdentityId, ct).ConfigureAwait(false);
        if (existing is null || existing.Role != IdentityRole.RelayHost)
        {
            return DomainResult.Failure(new DomainError(
                "RELAY_NOT_SELF_HOSTED", "Only self-hosted exchanges have an editable profile."));
        }

        var renameResult = existing.Rename(trimmed);
        if (renameResult.IsFailure)
        {
            return renameResult;
        }

        await _profiles.SaveAsync(existing, ct).ConfigureAwait(false);

        var settingsEntity = await _settings.GetAsync(relayIdentityId.Value, ct).ConfigureAwait(false)
            ?? new IdentityLaunchSettings(preferredPort, null, false, 0);
        await _settings.SaveAsync(
                relayIdentityId.Value,
                settingsEntity with { PreferredPort = preferredPort },
                ct)
            .ConfigureAwait(false);

        return DomainResult.Success();
    }

    public Task<DomainResult> LinkPersonaAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId personaId,
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => LinkPersonaCoreAsync(relayIdentityId, personaId, t), ct);

    private async Task<DomainResult> LinkPersonaCoreAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId personaId,
        CancellationToken ct)
    {
        var result = await _directory
            .LinkIdentityAsync(relayIdentityId, personaId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, ct: ct)
            .ConfigureAwait(false);
        return result.IsFailure ? DomainResult.Failure(result.Error) : DomainResult.Success();
    }

    // Settings-row decision: UnlinkPersonaAsync removes only the persona↔relay mailbox
    // binding — the relay's identity_settings row (PreferredPort/SidebarOrder) persists for
    // the life of the relay registration so re-linking keeps its launch preferences. A future
    // delete-exchange feature MUST call _settings.DeleteAsync(relayIdentityId.Value, ct)
    // inside the same operation.
    public Task<DomainResult> UnlinkPersonaAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId personaId,
        bool purgeQueuedEnvelopes,
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => UnlinkPersonaCoreAsync(relayIdentityId, personaId, purgeQueuedEnvelopes, t), ct);

    private async Task<DomainResult> UnlinkPersonaCoreAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId personaId,
        bool purgeQueuedEnvelopes,
        CancellationToken ct)
    {
        if (purgeQueuedEnvelopes)
        {
            // Self-hosted exchange: the relay queue lives in this same vault — purge is
            // verifiable local deletion. Tokens must be read before the binding is removed.
            var tokensResult = await _directory
                .GetMailboxTokensAsync(personaId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, relayIdentityId, ct)
                .ConfigureAwait(false);
            if (tokensResult.IsSuccess && tokensResult.Value is { } tokens)
            {
                await _capabilities
                    .PurgeMailboxAsync(new RelayDeviceAccountId(tokens.OwnerIdentityId, tokens.DeviceId), ct)
                    .ConfigureAwait(false);
            }
        }

        return await _directory
            .UnlinkIdentityAsync(relayIdentityId, personaId, Percolator.Domain.Identities.ValueObjects.DeviceId.Primary, ct)
            .ConfigureAwait(false);
    }

    public async Task<int?> StartSelfHostedEndpointAsync(
        ExchangeLaunchDescriptor exchange,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(exchange);

        if (_transport.IsRunning)
        {
            // The session owns a single transport singleton — a second self-hosted exchange
            // shares the already-bound listener rather than failing the launch.
            exchange.Lease.Dispose();
            return _transport.BoundPort?.Value;
        }

        // The lease holds a loopback socket claiming the port; left open it shadows
        // 0.0.0.0-bound traffic addressed to 127.0.0.1 (loopback hits the lease's
        // never-accepting listener). The transport now takes over the socket.
        exchange.Lease.Dispose();
        _selfHostedRelay.SetRelayIdentity(new PublicIdentityId(exchange.RelayIdentityId));
        await _transport
            .StartAsync(IPAddress.Any, new PortNumber(exchange.RequestedPort), ct)
            .ConfigureAwait(false);
        if (_transport.BoundPort is { } boundPort)
        {
            // The lease may have landed off the preferred port — converge the stored
            // endpoint so linked personas dial the port actually bound.
            var convergence = await _directory
                .UpdateLocalRelayHostEndpointAsync(
                    new PublicIdentityId(exchange.RelayIdentityId),
                    RelayEndpoint.FromHostAndPort(SelfHostedBindHost, boundPort.Value),
                    ct)
                .ConfigureAwait(false);
            if (convergence.IsFailure)
            {
                _logger.LogWarning(
                    "Failed to persist bound endpoint {Endpoint} for self-hosted relay {RelayId}: {Error}",
                    boundPort.Value,
                    exchange.RelayIdentityId,
                    convergence.Error.Description);
            }
        }

        return _transport.BoundPort?.Value;
    }

    public Task<DomainResult> DeleteSelfHostedAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => DeleteSelfHostedCoreAsync(relayIdentityId, t), ct);

    private async Task<DomainResult> DeleteSelfHostedCoreAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct)
    {
        var relays = await _directory.ListAsync(ct).ConfigureAwait(false);
        var entry = relays.FirstOrDefault(r => r.RelayIdentityId == relayIdentityId);
        if (entry is null || !entry.IsLocalRelayHost)
        {
            return DomainResult.Failure(new DomainError(
                "RELAY_NOT_SELF_HOSTED", "Only a self-hosted exchange can be deleted through this operation."));
        }

        // Stop the shared listener only when THIS exchange owns the identity context —
        // deleting a stopped exchange must not kill a different exchange's listener.
        if (_selfHostedRelay.RelayIdentityId?.Value == relayIdentityId.Value)
        {
            await _transport.StopAsync(ct).ConfigureAwait(false);
            _selfHostedRelay.ClearRelayIdentity();
        }

        foreach (var personaId in entry.LinkedOwnerIdentityIds)
        {
            var unlinkResult = await _relayDeletionWorkflow
                .UnlinkPersonaFromRelayAsync(personaId, relayIdentityId, purgeOrDeleteMailbox: false, ct)
                .ConfigureAwait(false);
            if (unlinkResult.IsFailure)
            {
                return unlinkResult;
            }
        }

        var deleteResult = await _relayDeletionWorkflow
            .DeleteExchangeRegistrationAsync(relayIdentityId, ct)
            .ConfigureAwait(false);
        if (deleteResult.IsFailure)
        {
            return deleteResult;
        }

        var selected = (await _selectionStore.LoadAsync(ct).ConfigureAwait(false))
            .Where(id => id != relayIdentityId.Value)
            .ToList();
        await _selectionStore.SaveAsync(selected, ct).ConfigureAwait(false);

        return DomainResult.Success();
    }

    public Task<DomainResult> ProvisionLinkedMailboxesAsync(
        IEnumerable<PublicIdentityId> personaIds,
        CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => ProvisionLinkedMailboxesCoreAsync(personaIds, t), ct);

    private async Task<DomainResult> ProvisionLinkedMailboxesCoreAsync(
        IEnumerable<PublicIdentityId> personaIds,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(personaIds);

        var failures = new List<string>();
        var distinctPersonaIds = personaIds.Distinct().ToList();

        // Phase 1: provision every persona's linked mailboxes — failures aggregate.
        foreach (var personaId in distinctPersonaIds)
        {
            var result = await _directory
                .ProvisionLinkedMailboxesAsync(personaId, ct)
                .ConfigureAwait(false);
            if (result.IsFailure)
            {
                failures.Add($"{personaId.Value}: {result.Error.Description}");
            }
        }

        // Phase 2: single directory read after all provisioning — provisioning can add
        // links, so the snapshot must be post-provision (not hoisted above phase 1).
        var allRelays = await _directory.ListAsync(ct).ConfigureAwait(false);
        foreach (var personaId in distinctPersonaIds)
        {
            var relays = allRelays
                .Where(e => e.LinkedOwnerIdentityIds.Contains(personaId))
                .ToList();
            foreach (var entry in relays)
            {
                try
                {
                    await _preKeyMaintenance
                        .EvaluateAsync(
                            new MailboxDrainTarget(personaId, entry.RelayIdentityId, entry.Endpoint),
                            forced: true,
                            ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    failures.Add($"{personaId.Value}: pre-key evaluation threw {ex.GetType().Name}: {ex.Message}");
                }
            }

            if (relays.Count > 0)
            {
                var profile = await _profiles.GetByIdAsync(personaId, ct).ConfigureAwait(false);
                if (profile is not null)
                {
                    using var scope = _scopeFactory.CreateScope();
                    var publishResult = await scope.ServiceProvider
                        .GetRequiredService<IProfileSyncWorkflow>()
                        .PublishOwnProfileAsync(
                            new PublishOwnProfileCommand(personaId, profile.DisplayName, AdvanceRevision: false),
                            ct)
                        .ConfigureAwait(false);
                    if (publishResult.IsFailure)
                    {
                        failures.Add($"{personaId.Value}: {publishResult.Error.Description}");
                    }
                }
            }
        }

        return failures.Count == 0
            ? DomainResult.Success()
            : DomainResult.Failure(new DomainError(
                "MAILBOX_PROVISION_FAILED",
                $"Mailbox provisioning failed for {failures.Count} persona(s): {string.Join("; ", failures)}"));
    }

    private static ExchangeDirectoryEntry ToEntry(
        RelayDirectoryEntry relay,
        IReadOnlyDictionary<PublicIdentityId, IdentityLaunchSettings> settings) =>
        new(
            relay.RelayIdentityId.Value,
            relay.DisplayName,
            relay.Endpoint.Value,
            settings.TryGetValue(relay.RelayIdentityId, out var entity)
                ? entity.PreferredPort
                : relay.Endpoint.Port ?? DefaultPreferredPort,
            entity?.LastBoundPort,
            relay.IsLocalRelayHost,
            relay.LinkedOwnerIdentityIds.Select(id => id.Value).ToList());
}
