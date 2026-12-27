// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Shell.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Percolator.Desktop.Common.Services;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Transports.Models;
using Percolator.Desktop.Features.Transports.ViewModels;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// Default <see cref="IShareInvitationLauncher"/>. Scoped vault ports resolve per call via
/// the session scope factory — the singleton holds no repositories or stores ([VM-003]).
/// </summary>
public sealed class ShareInvitationLauncher : IShareInvitationLauncher
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ICurrentPersonaService _currentPersonaService;
    private readonly IWindowManager _windowManager;
    private readonly ILogger<ShareInvitationLauncher> _logger;

    public ShareInvitationLauncher(
        IServiceScopeFactory scopeFactory,
        ICurrentPersonaService currentPersonaService,
        IWindowManager windowManager,
        ILogger<ShareInvitationLauncher> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _currentPersonaService = currentPersonaService ?? throw new ArgumentNullException(nameof(currentPersonaService));
        _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task ShowAsync(CancellationToken ct = default)
    {
        var persona = _currentPersonaService.CurrentPersona;
        if (persona is null || !persona.IdentityId.IsValid)
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var identityKeyStore = scope.ServiceProvider.GetRequiredService<ILocalIdentityKeyStore>();
            var relayDirectory = scope.ServiceProvider.GetRequiredService<IRelayDirectory>();

            var identityKey = await identityKeyStore
                .GetIdentityPublicKeyAsync(persona.IdentityId)
                .ConfigureAwait(true);

            var allRelays = await relayDirectory.ListAsync().ConfigureAwait(true);
            var linkedEntries = allRelays
                .Where(r => r.LinkedOwnerIdentityIds.Contains(persona.IdentityId))
                .ToList();
            IReadOnlyList<RelayEndpoint> linkedRelays = linkedEntries
                .Select(r => r.Endpoint)
                .Distinct()
                .ToList();
            var relaySigningKeys = new Dictionary<RelayEndpoint, IdentityKey>();
            foreach (var entry in linkedEntries)
            {
                if (entry.RelaySigningPublicKey is not null)
                {
                    relaySigningKeys.TryAdd(entry.Endpoint, entry.RelaySigningPublicKey);
                }
            }

            var dialogParams = new ShareInvitationDialogParams(
                IdentityId: persona.IdentityId,
                IdentityKey: identityKey,
                RelayEndpoint: linkedRelays.FirstOrDefault(),
                AvailableRelays: linkedRelays,
                RelaySigningKeys: relaySigningKeys);

            await _windowManager.ShowDialogAsync<ShareInvitationDialogViewModel, ShareInvitationDialogParams>(dialogParams);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open Share Invitation dialog");
        }
    }
}
