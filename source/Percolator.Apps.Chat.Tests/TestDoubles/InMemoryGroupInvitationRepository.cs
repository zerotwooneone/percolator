using System.Collections.Concurrent;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Domain.Identities;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

public sealed class InMemoryGroupInvitationRepository : IGroupInvitationRepository
{
    private readonly ConcurrentDictionary<(PublicIdentityId Recipient, InvitationId Id), PendingGroupInvitation> _storage = new();

    public IReadOnlyCollection<PendingGroupInvitation> All => _storage.Values.ToList();

    public Task AddAsync(PendingGroupInvitation invitation, CancellationToken ct = default)
    {
        _storage[(invitation.RecipientIdentityId, invitation.InvitationId)] = invitation;
        return Task.CompletedTask;
    }

    public Task<PendingGroupInvitation?> GetByIdAsync(PublicIdentityId recipientId, InvitationId invitationId, CancellationToken ct = default)
    {
        _storage.TryGetValue((recipientId, invitationId), out var invitation);
        return Task.FromResult(invitation);
    }

    public Task UpdateAsync(PendingGroupInvitation invitation, CancellationToken ct = default)
    {
        _storage[(invitation.RecipientIdentityId, invitation.InvitationId)] = invitation;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PendingGroupInvitation>> GetAllPendingAsync(PublicIdentityId? recipientId = null, CancellationToken ct = default)
    {
        var list = _storage.Values
            .Where(i => i.Status == GroupInvitationStatus.Pending)
            .Where(i => recipientId is null || i.RecipientIdentityId == recipientId)
            .ToList();
        return Task.FromResult<IReadOnlyList<PendingGroupInvitation>>(list);
    }

    public Task<int> PurgeExpiredAsync(ulong currentTimestampUnixMs, CancellationToken ct = default)
    {
        int purgedCount = 0;
        foreach (var kvp in _storage)
        {
            if (kvp.Value.CheckExpiration(currentTimestampUnixMs))
            {
                purgedCount++;
            }
        }
        return Task.FromResult(purgedCount);
    }
}
