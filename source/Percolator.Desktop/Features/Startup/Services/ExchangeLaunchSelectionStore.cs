// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Startup.Services;

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Storage;

public sealed class ExchangeLaunchSelectionStore : IExchangeLaunchSelectionStore
{
    private readonly IDesktopSettingsRepository _settings;
    private readonly ILogger<ExchangeLaunchSelectionStore> _logger;

    public ExchangeLaunchSelectionStore(
        IDesktopSettingsRepository settings,
        ILogger<ExchangeLaunchSelectionStore> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IReadOnlyCollection<Guid>> LoadAsync(CancellationToken ct = default)
    {
        var raw = await _settings
            .GetAppSettingAsync(VaultSettingKeys.SelectedExchangeIds, ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new HashSet<Guid>();
        }

        try
        {
            return JsonSerializer.Deserialize<Guid[]>(raw)?.ToHashSet() ?? new HashSet<Guid>();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Ignoring corrupt {Key} value; no exchange launch selection restored.", VaultSettingKeys.SelectedExchangeIds);
            return new HashSet<Guid>();
        }
    }

    public Task SaveAsync(IReadOnlyCollection<Guid> relayIdentityIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(relayIdentityIds);
        return _settings.SetAppSettingAsync(
            VaultSettingKeys.SelectedExchangeIds,
            JsonSerializer.Serialize(relayIdentityIds),
            ct);
    }
}
