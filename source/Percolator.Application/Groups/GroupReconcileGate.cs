using System.Collections.Concurrent;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;

namespace Percolator.Application.Groups;

public interface IGroupReconcileGate
{
    ValueTask<DomainResult> ExecuteCoalescedAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        Func<CancellationToken, ValueTask<DomainResult>> reconcileAction,
        CancellationToken ct = default);
}

public sealed class GroupReconcileGate : IGroupReconcileGate
{
    private readonly IDateTimeProvider _timeProvider;
    private readonly TimeSpan _cooldown;
    private readonly ConcurrentDictionary<(ChannelId, PublicIdentityId), GateState> _gates = new();

    private sealed class GateState
    {
        public readonly object Sync = new();
        public Task<DomainResult>? InFlight;
        public DateTimeOffset? LastCompletedAtUtc;
    }

    public GroupReconcileGate(IDateTimeProvider timeProvider, TimeSpan? attemptCooldown = null)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _cooldown = attemptCooldown ?? TimeSpan.FromSeconds(5);
    }

    public async ValueTask<DomainResult> ExecuteCoalescedAsync(
        ChannelId channelId,
        PublicIdentityId localOwnerId,
        Func<CancellationToken, ValueTask<DomainResult>> reconcileAction,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reconcileAction);

        var gate = _gates.GetOrAdd((channelId, localOwnerId), static _ => new GateState());
        Task<DomainResult> task;

        lock (gate.Sync)
        {
            if (gate.InFlight is not null)
            {
                task = gate.InFlight;
            }
            else if (gate.LastCompletedAtUtc is { } lastCompleted &&
                     _timeProvider.UtcNow < lastCompleted + _cooldown)
            {
                return DomainResult.Failure(new DomainError(
                    "RECONCILE_COOLDOWN_ACTIVE",
                    "Pending-author group reconcile is in cooldown."));
            }
            else
            {
                task = RunAndRecordAsync(gate, reconcileAction, ct);
                gate.InFlight = task;
            }
        }

        return await task.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task<DomainResult> RunAndRecordAsync(
        GateState gate,
        Func<CancellationToken, ValueTask<DomainResult>> reconcileAction,
        CancellationToken ct)
    {
        try
        {
            return await reconcileAction(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (gate.Sync)
            {
                gate.LastCompletedAtUtc = _timeProvider.UtcNow;
                gate.InFlight = null;
            }
        }
    }
}
