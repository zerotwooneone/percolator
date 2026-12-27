using Microsoft.Extensions.Logging;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;

namespace Percolator.Application.Groups;

/// <summary>
/// Confirms whether a locally-pending group member has been promoted to active on the relay.
/// A reconcile that completed or failed moments before an envelope arrives can lag a promotion
/// commit, so transient gate outcomes (RECONCILE_COOLDOWN_ACTIVE, relay faults) are retried
/// rather than treated as "not a member"; the gate keeps the relay-call rate limit regardless
/// of retry count. Terminal failures (evicted owner, missing channel/credentials) cannot
/// self-heal and are not retried. The wait between attempts is wall-clock Task.Delay — the
/// bound is the attempt count, which stays deterministic under frozen test clocks; tests
/// inject a small maxAttempts/retryDelay pair.
/// </summary>
public sealed class PendingGroupMembershipConfirmer
{
    public const int DefaultMaxAttempts = 30; // ~12s at the default delay — spans two 5s cooldown windows
    public static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromMilliseconds(400);

    private static readonly HashSet<string> TerminalReconcileErrorCodes = new(StringComparer.Ordinal)
    {
        DomainErrorCodes.InvalidZkProof,
        DomainErrorCodes.ChannelNotFound,
        DomainErrorCodes.CredentialsNotFound,
        DomainErrorCodes.UnauthorizedGroup,
    };

    private readonly IGroupReconcileGate _reconcileGate;
    private readonly IGroupStateSynchronizer _groupStateSynchronizer;
    private readonly IChannelRepository _channelRepository;
    private readonly ILogger<PendingGroupMembershipConfirmer> _logger;
    private readonly int _maxAttempts;
    private readonly TimeSpan _retryDelay;

    public PendingGroupMembershipConfirmer(
        IGroupReconcileGate reconcileGate,
        IGroupStateSynchronizer groupStateSynchronizer,
        IChannelRepository channelRepository,
        ILogger<PendingGroupMembershipConfirmer> logger,
        int maxAttempts = DefaultMaxAttempts,
        TimeSpan? retryDelay = null)
    {
        _reconcileGate = reconcileGate ?? throw new ArgumentNullException(nameof(reconcileGate));
        _groupStateSynchronizer = groupStateSynchronizer ?? throw new ArgumentNullException(nameof(groupStateSynchronizer));
        _channelRepository = channelRepository ?? throw new ArgumentNullException(nameof(channelRepository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        if (maxAttempts <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), maxAttempts, "Must be at least 1.");
        }
        _maxAttempts = maxAttempts;
        _retryDelay = retryDelay ?? DefaultRetryDelay;
    }

    public async ValueTask<bool> TryConfirmActiveMembershipAsync(
        ChannelId channelId,
        PublicIdentityId ownerId,
        PublicIdentityId memberId,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt < _maxAttempts; attempt++)
        {
            var reconcileResult = await _reconcileGate.ExecuteCoalescedAsync(
                channelId,
                ownerId,
                token => _groupStateSynchronizer.ReconcileFromRelayAsync(channelId, ownerId, token),
                ct).ConfigureAwait(false);

            if (reconcileResult.IsSuccess)
            {
                var group = await _channelRepository.GetGroupByIdAsync(channelId, ct).ConfigureAwait(false);
                if (group == null || !group.ActiveMembers.Any(m => m.Id == ownerId))
                {
                    return false;
                }
                if (group.ActiveMembers.Any(m => m.Id == memberId))
                {
                    return true;
                }
                if (!group.PendingMembers.Any(m => m.Id == memberId))
                {
                    return false;
                }
                // Still pending after a fresh reconcile — the promotion may have committed
                // while the fetch was in flight; wait briefly and re-check.
            }
            else
            {
                var errorCode = reconcileResult.Error!.Code;
                if (TerminalReconcileErrorCodes.Contains(errorCode))
                {
                    _logger.LogWarning(
                        "Pending-member reconcile failed terminally for channel {ChannelId} member {MemberId}: {ErrorCode}",
                        channelId, memberId, errorCode);
                    return false;
                }
            }

            if (attempt + 1 < _maxAttempts)
            {
                await Task.Delay(_retryDelay, ct).ConfigureAwait(false);
            }
        }

        _logger.LogWarning(
            "Pending-member confirmation exhausted {MaxAttempts} attempts for channel {ChannelId} member {MemberId}",
            _maxAttempts, channelId, memberId);
        return false;
    }
}
