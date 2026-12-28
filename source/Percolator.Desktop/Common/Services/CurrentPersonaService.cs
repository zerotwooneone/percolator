// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Percolator.Application.Profiles.Events;
using Percolator.Desktop.Features.Shell.Models;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Ports;
using Percolator.PluginSdk.Events;
using R3;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// Session-scoped presentation state service holding and publishing the active persona
/// in the desktop shell (INV-DESKTOP-STATEFUL-PROJECTIONS, DEP-DESKTOP-PERSONA-ISOLATION).
/// Operates on in-memory presentation models initialized at session handoff; profile
/// updates arrive via <see cref="LocalPersonaProfileUpdatedEvent"/> and unread totals are
/// pushed by <c>ConversationStateService</c> — both refresh <see cref="ActivePersonasChanged"/>
/// without implying a persona switch.
/// </summary>
public sealed class CurrentPersonaService : ICurrentPersonaService, IDisposable
{
    private readonly ILogger<CurrentPersonaService> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly Subject<ActivePersonaModel?> _currentPersonaChanged = new();
    private readonly Subject<IReadOnlyList<ActivePersonaModel>> _activePersonasChanged = new();
    private readonly List<ActivePersonaModel> _activePersonas = new();
    private readonly object _gate = new();
    private DisposableBag _bag;
    private ActivePersonaModel? _currentPersona;
    private bool _disposed;

    public CurrentPersonaService(
        ILogger<CurrentPersonaService> logger,
        IServiceScopeFactory scopeFactory,
        IEventSubscriber eventSubscriber)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        ArgumentNullException.ThrowIfNull(eventSubscriber);

        eventSubscriber.ObserveEvent<LocalPersonaProfileUpdatedEvent>()
            .SubscribeAwait(async (evt, ct) =>
            {
                // The profile repository is scoped — a singleton must never capture it.
                using var scope = _scopeFactory.CreateScope();
                var profile = await scope.ServiceProvider
                    .GetRequiredService<IIdentityProfileRepository>()
                    .GetByIdAsync(evt.PersonaId, ct)
                    .ConfigureAwait(false);
                ApplyProfileUpdate(evt.PersonaId, evt.DisplayName, evt.StatusBio, profile?.AvatarPng?.ToArray());
            }, AwaitOperation.Drop)
            .AddTo(ref _bag);
    }

    public ActivePersonaModel? CurrentPersona
    {
        get
        {
            lock (_gate) return _currentPersona;
        }
    }

    public IReadOnlyList<ActivePersonaModel> ActivePersonas
    {
        get
        {
            lock (_gate) return _activePersonas.ToList();
        }
    }

    public Observable<ActivePersonaModel?> CurrentPersonaChanged => _currentPersonaChanged;

    public Observable<IReadOnlyList<ActivePersonaModel>> ActivePersonasChanged => _activePersonasChanged;

    public void InitializeActivePersonas(IEnumerable<ActivePersonaModel> personas)
    {
        ArgumentNullException.ThrowIfNull(personas);

        lock (_gate)
        {
            _activePersonas.Clear();
            _activePersonas.AddRange(personas);

            if (_currentPersona == null && _activePersonas.Count > 0)
            {
                _currentPersona = _activePersonas[0];
                _logger.LogInformation("Current persona initialized to primary: {IdentityId} ({DisplayName})",
                    _currentPersona.IdentityId, _currentPersona.DisplayName);
                _currentPersonaChanged.OnNext(_currentPersona);
            }
        }
    }

    public void SelectPersona(ActivePersonaModel persona)
    {
        if (_disposed) return;
        ArgumentNullException.ThrowIfNull(persona);

        lock (_gate)
        {
            if (!_activePersonas.Any(p => p.IdentityId == persona.IdentityId))
            {
                _activePersonas.Add(persona);
            }

            _currentPersona = persona;
            _logger.LogInformation("Current persona selected: {IdentityId} ({DisplayName})",
                persona.IdentityId, persona.DisplayName);
        }

        _currentPersonaChanged.OnNext(persona);
    }

    public bool SelectPersonaById(PublicIdentityId personaId)
    {
        if (_disposed || !personaId.IsValid) return false;

        ActivePersonaModel? selected = null;
        lock (_gate)
        {
            selected = _activePersonas.FirstOrDefault(p => p.IdentityId == personaId);
            if (selected == null)
            {
                _logger.LogWarning("Cannot select persona {PersonaId}; not found in active session personas", personaId);
                return false;
            }

            _currentPersona = selected;
            _logger.LogInformation("Current persona switched to {IdentityId} ({DisplayName})",
                selected.IdentityId, selected.DisplayName);
        }

        _currentPersonaChanged.OnNext(selected);
        return true;
    }

    public void SetPersonaUnreadCount(PublicIdentityId personaId, int unreadCount)
    {
        if (_disposed || !personaId.IsValid) return;

        IReadOnlyList<ActivePersonaModel>? snapshot = null;
        lock (_gate)
        {
            var index = _activePersonas.FindIndex(p => p.IdentityId == personaId);
            if (index < 0 || _activePersonas[index].UnreadCount == unreadCount)
            {
                return;
            }

            var updated = _activePersonas[index] with { UnreadCount = unreadCount };
            _activePersonas[index] = updated;
            if (_currentPersona?.IdentityId == personaId)
            {
                _currentPersona = updated;
            }

            snapshot = _activePersonas.ToList();
        }

        _activePersonasChanged.OnNext(snapshot);
    }

    private void ApplyProfileUpdate(PublicIdentityId personaId, string displayName, string? statusBio, byte[]? avatarPng)
    {
        if (_disposed) return;

        IReadOnlyList<ActivePersonaModel>? snapshot = null;
        lock (_gate)
        {
            var index = _activePersonas.FindIndex(p => p.IdentityId == personaId);
            if (index < 0)
            {
                return;
            }

            var updated = _activePersonas[index] with
            {
                DisplayName = displayName,
                StatusBio = statusBio,
                AvatarBytes = avatarPng
            };
            _activePersonas[index] = updated;
            if (_currentPersona?.IdentityId == personaId)
            {
                _currentPersona = updated;
            }

            snapshot = _activePersonas.ToList();
        }

        _activePersonasChanged.OnNext(snapshot);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _bag.Dispose();
        _currentPersonaChanged.Dispose();
        _activePersonasChanged.Dispose();
    }
}
