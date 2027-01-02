// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Apps.FileTransfer.Domain.TransferNegotiation;
using Percolator.Desktop.Common.Storage;

/// <summary>
/// Session-scoped <see cref="ITransferDismissalService"/> — instance-only state (zero statics)
/// so dismissed ids can't bleed across persona switches or linger after vault lock. Lazy-loads
/// the persisted GUID set once per session from <c>"chat.dismissedTransferSessions"</c>.
/// All state access is serialized through <see cref="_gate"/>: callers invoke this service
/// with <c>ConfigureAwait(false)</c> and fire-and-forget, so continuations can resume on
/// thread-pool threads concurrent with UI-thread access.
/// </summary>
public sealed class TransferDismissalService : ITransferDismissalService
{
    private const string DismissedKey = "chat.dismissedTransferSessions";

    private readonly IDesktopSettingsRepository _settings;
    private readonly HashSet<TransferSessionId> _dismissed = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _loaded;

    public TransferDismissalService(IDesktopSettingsRepository settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public async Task<IReadOnlySet<TransferSessionId>> GetDismissedAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(ct).ConfigureAwait(false);
            return _dismissed.ToHashSet();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DismissAsync(TransferSessionId id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(ct).ConfigureAwait(false);
            if (_dismissed.Add(id))
            {
                await PersistAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DismissManyAsync(IEnumerable<TransferSessionId> ids, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(ct).ConfigureAwait(false);
            var changed = false;
            foreach (var id in ids)
            {
                changed |= _dismissed.Add(id);
            }

            if (changed)
            {
                await PersistAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task PruneAsync(IEnumerable<TransferSessionId> liveIds, CancellationToken ct = default)
    {
        var live = liveIds.ToHashSet();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(ct).ConfigureAwait(false);
            if (_dismissed.RemoveWhere(id => !live.Contains(id)) > 0)
            {
                await PersistAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Only called while holding <see cref="_gate"/>.</summary>
    private async Task EnsureLoadedAsync(CancellationToken ct)
    {
        if (_loaded)
        {
            return;
        }

        var raw = await _settings.GetAppSettingAsync(DismissedKey, ct).ConfigureAwait(false);
        _loaded = true;
        if (string.IsNullOrEmpty(raw))
        {
            return;
        }

        // Tolerate corrupt entries — a bad GUID simply isn't restored.
        foreach (var token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Guid.TryParse(token, out var guid))
            {
                _dismissed.Add(TransferSessionId.FromGuid(guid));
            }
        }
    }

    /// <summary>Only called while holding <see cref="_gate"/>.</summary>
    private Task PersistAsync(CancellationToken ct) =>
        _settings.SetAppSettingAsync(DismissedKey, string.Join(',', _dismissed.Select(id => id.Value)), ct);
}
