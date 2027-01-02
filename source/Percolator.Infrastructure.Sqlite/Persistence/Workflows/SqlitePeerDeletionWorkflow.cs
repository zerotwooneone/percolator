namespace Percolator.Infrastructure.Persistence.Workflows;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Percolator.Application.Connections;
using Percolator.Application.Connections.Events;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.PluginSdk.Events;

/// <summary>
/// Atomic peer teardown: removes a contact and all wire/UX state (channels, messages,
/// ratchet sessions, routing) while retaining identity key pins for re-add detection.
/// </summary>
public sealed class SqlitePeerDeletionWorkflow : IPeerDeletionWorkflow
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbFactory;
    private readonly IEventPublisher _eventPublisher;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IChannelLockService _channelLockService;
    private readonly ILogger<SqlitePeerDeletionWorkflow> _logger;

    public SqlitePeerDeletionWorkflow(
        IDbContextFactory<PercolatorDbContext> dbFactory,
        IEventPublisher eventPublisher,
        IDateTimeProvider timeProvider,
        IChannelLockService channelLockService,
        ILogger<SqlitePeerDeletionWorkflow> logger)
    {
        _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _channelLockService = channelLockService ?? throw new ArgumentNullException(nameof(channelLockService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<DomainResult> ClearChannelHistoryAsync(
        PublicIdentityId ownerId, ChannelId channelId, CancellationToken ct = default)
    {
        if (!ownerId.IsValid || !channelId.IsValid)
        {
            return DomainResult.Failure(new DomainError("INVALID_ARGUMENT", "Owner or channel id is not valid."));
        }

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var channelGuid = channelId.Value;
            var ownerGuid = ownerId.Value;

            // The owner must own the direct channel or be a member of the group channel.
            var isAuthorized = await db.ChatChannels.AnyAsync(c =>
                    c.Id == channelGuid &&
                    ((c.Type == ChatChannelTypes.Direct && c.OwnerIdentityId == ownerGuid) ||
                     (c.Type == ChatChannelTypes.Group && db.ChatChannelMembers.Any(m => m.ChannelId == channelGuid && m.MemberIdentityId == ownerGuid))),
                    ct).ConfigureAwait(false);
            if (!isAuthorized)
            {
                return DomainResult.Failure(new DomainError("CHANNEL_NOT_OWNED", "Channel is not owned by this persona."));
            }

            db.ChatMessages.RemoveRange(db.ChatMessages.Where(m => m.ChannelId == channelGuid));
            db.ChatChannelPayloads.RemoveRange(db.ChatChannelPayloads.Where(p => p.ChannelId == channelGuid));
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Clear-history failed for channel {ChannelId} owned by {OwnerId}", channelId, ownerId);
            return DomainResult.Failure(new DomainError("CLEAR_HISTORY_FAILED", "Failed to clear channel history."));
        }

        await _eventPublisher.PublishAsync(
            new ChannelHistoryClearedEvent(ownerId, channelId, _timeProvider.UtcNow), ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async Task<DomainResult> DeletePeerAsync(
        PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken ct = default)
    {
        if (!ownerId.IsValid || !remotePeerId.IsValid)
        {
            return DomainResult.Failure(new DomainError("INVALID_ARGUMENT", "Owner or peer id is not valid."));
        }

        List<Guid> channelGuids;
        var pairwiseGates = await AcquirePairwiseGatesAsync(ownerId, remotePeerId, ct).ConfigureAwait(false);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

            var ownerGuid = ownerId.Value;
            var peerGuid = remotePeerId.Value;
            var ownerBytes = ownerId.ToByteArray();
            var peerBytes = remotePeerId.ToByteArray();

            channelGuids = await db.ChatChannels
                .Where(c => c.Type == ChatChannelTypes.Direct && c.OwnerIdentityId == ownerGuid && c.RemotePeerId == peerGuid)
                .Select(c => c.Id)
                .ToListAsync(ct).ConfigureAwait(false);

            db.ChatMessages.RemoveRange(
                db.ChatMessages.Where(m => channelGuids.Contains(m.ChannelId)));
            db.ChatChannels.RemoveRange(
                db.ChatChannels.Where(c => channelGuids.Contains(c.Id)));
            db.VaultRatchetSessions.RemoveRange(
                db.VaultRatchetSessions.Where(s => s.OwnerIdentityId == ownerGuid && s.RemotePeerId == peerGuid));
            db.VaultPendingHandshakes.RemoveRange(
                db.VaultPendingHandshakes.Where(h => h.RecipientIdentityId == ownerGuid && h.SenderIdentityId == peerGuid));
            db.OpsOutboxJobs.RemoveRange(
                db.OpsOutboxJobs.Where(j => j.OwnerIdentityId == ownerGuid && j.RecipientId == peerGuid));
            db.PeerMailboxRouting.RemoveRange(
                db.PeerMailboxRouting.Where(r => r.OwnerIdentityId == ownerGuid && r.PeerId == peerGuid));
            db.PeerDeviceRegistrations.RemoveRange(
                db.PeerDeviceRegistrations.Where(r => r.OwnerIdentityId == ownerGuid && r.PeerIdentityId == peerGuid));
            db.PeerProfiles.RemoveRange(
                db.PeerProfiles.Where(p => p.OwnerIdentityId == ownerGuid && p.PeerId == peerGuid));
            db.PeerProfileSnapshots.RemoveRange(
                db.PeerProfileSnapshots.Where(p => p.OwnerIdentityId == ownerGuid && p.PeerId == peerGuid));
            db.PeerIntroductionConsents.RemoveRange(
                db.PeerIntroductionConsents.Where(c => c.LocalIdentityId == ownerBytes && c.RemotePeerId == peerBytes));
            // PeerIdentityKeyPins retained: pins persist for the lifetime of the local persona
            // so deleted-and-re-added contacts cannot silently swap identity keys.
            db.PeerContacts.RemoveRange(
                db.PeerContacts.Where(c => c.OwnerIdentityId == ownerGuid && c.RemotePeerId == peerGuid));

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Peer deletion failed for {PeerId} owned by {OwnerId}", remotePeerId, ownerId);
            return DomainResult.Failure(new DomainError("PEER_DELETE_FAILED", "Failed to delete the peer."));
        }
        finally
        {
            foreach (var gate in pairwiseGates)
            {
                gate.Dispose();
            }
        }

        await _eventPublisher.PublishAsync(new PeerContactDeletedEvent(
            ownerId,
            remotePeerId,
            channelGuids.Select(ChannelId.FromGuid).ToList(),
            _timeProvider.UtcNow), ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async Task<DomainResult> BlockPeerAsync(
        PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken ct = default)
    {
        if (!ownerId.IsValid || !remotePeerId.IsValid)
        {
            return DomainResult.Failure(new DomainError("INVALID_ARGUMENT", "Owner or peer id is not valid."));
        }

        List<Guid> channelGuids;
        var pairwiseGates = await AcquirePairwiseGatesAsync(ownerId, remotePeerId, ct).ConfigureAwait(false);
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

            var ownerGuid = ownerId.Value;
            var peerGuid = remotePeerId.Value;

            var contact = await db.PeerContacts
                .FirstOrDefaultAsync(c => c.OwnerIdentityId == ownerGuid && c.RemotePeerId == peerGuid, ct)
                .ConfigureAwait(false);
            if (contact == null)
            {
                var now = _timeProvider.UtcNow;
                db.PeerContacts.Add(new PeerContactEntity
                {
                    OwnerIdentityId = ownerGuid,
                    RemotePeerId = peerGuid,
                    TrustLevel = (int)PeerTrustLevel.Blocked,
                    State = (int)ContactState.Rejected,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
            }
            else
            {
                contact.TrustLevel = (int)PeerTrustLevel.Blocked;
                contact.State = (int)ContactState.Rejected;
                contact.UpdatedAtUtc = _timeProvider.UtcNow;
            }

            channelGuids = await db.ChatChannels
                .Where(c => c.Type == ChatChannelTypes.Direct && c.OwnerIdentityId == ownerGuid && c.RemotePeerId == peerGuid)
                .Select(c => c.Id)
                .ToListAsync(ct).ConfigureAwait(false);

            db.ChatMessages.RemoveRange(
                db.ChatMessages.Where(m => channelGuids.Contains(m.ChannelId)));
            db.ChatChannels.RemoveRange(
                db.ChatChannels.Where(c => channelGuids.Contains(c.Id)));
            db.VaultRatchetSessions.RemoveRange(
                db.VaultRatchetSessions.Where(s => s.OwnerIdentityId == ownerGuid && s.RemotePeerId == peerGuid));
            db.VaultPendingHandshakes.RemoveRange(
                db.VaultPendingHandshakes.Where(h => h.RecipientIdentityId == ownerGuid && h.SenderIdentityId == peerGuid));
            db.OpsOutboxJobs.RemoveRange(
                db.OpsOutboxJobs.Where(j => j.OwnerIdentityId == ownerGuid && j.RecipientId == peerGuid));

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Peer block failed for {PeerId} owned by {OwnerId}", remotePeerId, ownerId);
            return DomainResult.Failure(new DomainError("PEER_BLOCK_FAILED", "Failed to block the peer."));
        }
        finally
        {
            foreach (var gate in pairwiseGates)
            {
                gate.Dispose();
            }
        }

        await _eventPublisher.PublishAsync(new PeerContactDeletedEvent(
            ownerId,
            remotePeerId,
            channelGuids.Select(ChannelId.FromGuid).ToList(),
            _timeProvider.UtcNow), ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    /// <summary>
    /// Acquires the deterministic pairwise channel gates for every relay the pair has
    /// state on (sessions, device registrations, mailbox routing, direct channels).
    /// Session writers
    /// (ingress pipeline, handshake responder/initiator, encryptor) all serialize on
    /// the same ids, so holding these gates across the delete transaction prevents a
    /// stale in-flight snapshot from being re-persisted after the rows are removed.
    /// </summary>
    private async Task<IReadOnlyList<IDisposable>> AcquirePairwiseGatesAsync(
        PublicIdentityId ownerId, PublicIdentityId remotePeerId, CancellationToken ct)
    {
        var ownerGuid = ownerId.Value;
        var peerGuid = remotePeerId.Value;

        List<Guid> relayGuids;
        await using (var probe = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            relayGuids = await probe.VaultRatchetSessions
                .Where(s => s.OwnerIdentityId == ownerGuid && s.RemotePeerId == peerGuid)
                .Select(s => s.RelayIdentityId)
                .Union(probe.PeerDeviceRegistrations
                    .Where(r => r.OwnerIdentityId == ownerGuid && r.PeerIdentityId == peerGuid)
                    .Select(r => r.RelayIdentityId))
                .Union(probe.PeerMailboxRouting
                    .Where(r => r.OwnerIdentityId == ownerGuid && r.PeerId == peerGuid)
                    .Select(r => r.RelayIdentityId))
                .Union(probe.ChatChannels
                    .Where(c => c.Type == ChatChannelTypes.Direct && c.OwnerIdentityId == ownerGuid && c.RemotePeerId == peerGuid && c.RelayIdentityId != null)
                    .Select(c => c.RelayIdentityId!.Value))
                .ToListAsync(ct).ConfigureAwait(false);
            relayGuids.RemoveAll(g => g == Guid.Empty);
        }

        var gates = new List<IDisposable>();
        try
        {
            foreach (var lockId in relayGuids
                .Select(g => ChannelId.DeterministicForDirect(ownerId, remotePeerId, PublicIdentityId.FromGuid(g)))
                .OrderBy(c => c.Value))
            {
                gates.Add(await _channelLockService.AcquireLockAsync(lockId, ct).ConfigureAwait(false));
            }
            return gates;
        }
        catch
        {
            foreach (var gate in gates)
            {
                gate.Dispose();
            }
            throw;
        }
    }
}
