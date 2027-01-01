// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/UiStateService.spec.md before modifying this file.

using Percolator.Desktop.Common.Collections;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Application.Ports;
using Percolator.Desktop.Common.Threading;
using Percolator.Application.Profiles.Events;
using Percolator.Domain.Identities;
using Percolator.PluginSdk.Events;
using R3;

namespace Percolator.Desktop.Common.Services;

/// <summary>
/// <see cref="IPersonaAvatarCache"/> backed by <see cref="IPeerProfileQueryService"/> (singleton)
/// and the scoped <see cref="IPeerAvatarQueryService"/> (resolved per call via a scope —
/// singleton must not capture scoped dependencies).
/// Cache entries are keyed on (owner, peer) and validated against the current profile
/// revision; only non-null PNG bytes are cached (no negative caching). Entries are
/// invalidated on <see cref="PeerProfileUpdatedApplicationEvent"/>.
/// </summary>
public sealed class PersonaAvatarCache : IPersonaAvatarCache
{
    private const int MaxEntries = 256;
    private readonly BoundedLruCache<(PublicIdentityId Owner, PublicIdentityId Peer), (uint Revision, byte[] Png)> _cache = new(MaxEntries);
    private readonly IServiceScopeFactory _scopeFactory;
    private DisposableBag _bag;

    public PersonaAvatarCache(IServiceScopeFactory scopeFactory, IEventSubscriber eventSubscriber)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        ArgumentNullException.ThrowIfNull(eventSubscriber);

        eventSubscriber.ObserveEvent<PeerProfileUpdatedApplicationEvent>()
            .Subscribe(evt => _cache.Remove((evt.OwnerIdentityId, evt.PeerId)))
            .AddTo(ref _bag);
    }

    public Task<byte[]?> GetPeerAvatarAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct = default) =>
        OffUiThread.RunAsync(t => GetPeerAvatarCoreAsync(ownerId, peerId, t), ct);

    private async Task<byte[]?> GetPeerAvatarCoreAsync(PublicIdentityId ownerId, PublicIdentityId peerId, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var query = scope.ServiceProvider.GetRequiredService<IPeerProfileQueryService>();

        var profile = await query.GetProfileAsync(ownerId, peerId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return null;
        }

        if (_cache.TryGet((ownerId, peerId), out var cached) && cached.Revision == profile.Revision)
        {
            return cached.Png;
        }

        var avatar = await scope.ServiceProvider.GetRequiredService<IPeerAvatarQueryService>()
            .GetAvatarAsync(ownerId, peerId, ct).ConfigureAwait(false);
        if (avatar is { Length: > 0 })
        {
            var png = avatar.ToArray();
            _cache.Set((ownerId, peerId), (profile.Revision, png));
            return png;
        }

        return null;
    }

    public void Dispose() => _bag.Dispose();
}
