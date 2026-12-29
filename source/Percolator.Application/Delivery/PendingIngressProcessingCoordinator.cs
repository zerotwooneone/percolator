using System.Collections.Concurrent;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Delivery;

/// <summary>
/// Singleton per-target gate serializing pending-ingress processing on
/// (OwnerIdentityId, RelayIdentityId, RecipientDeviceId). Live
/// <see cref="MailboxDrainService.ReceiveAsync"/> and replay
/// <see cref="MailboxDrainService.ReplayPendingAsync"/> run under fresh DI scopes,
/// so an instance lock cannot exclude them — the gate lives here so one spool row
/// is never processed by both paths at once (Signal's strictly-serial mailbox model).
/// </summary>
public sealed class PendingIngressProcessingCoordinator
{
    private readonly ConcurrentDictionary<TargetKey, SemaphoreSlim> _locks = new();

    public async ValueTask<IDisposable> AcquireAsync(
        PublicIdentityId ownerId,
        PublicIdentityId relayIdentityId,
        DeviceId recipientDeviceId,
        CancellationToken ct = default)
    {
        var semaphore = _locks.GetOrAdd(
            new TargetKey(ownerId, relayIdentityId, recipientDeviceId),
            _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(ct).ConfigureAwait(false);
        return new Releaser(semaphore);
    }

    private readonly record struct TargetKey(
        PublicIdentityId Owner,
        PublicIdentityId Relay,
        DeviceId RecipientDevice);

    private sealed class Releaser : IDisposable
    {
        private SemaphoreSlim? _semaphore;

        public Releaser(SemaphoreSlim semaphore)
        {
            _semaphore = semaphore;
        }

        public void Dispose()
        {
            var sem = Interlocked.Exchange(ref _semaphore, null);
            sem?.Release();
        }
    }
}
