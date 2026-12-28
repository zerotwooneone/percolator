namespace Percolator.Infrastructure.Persistence.Workflows;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Percolator.Application.Connections.Events;
using Percolator.Application.Delivery;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.PluginSdk.Events;

/// <summary>
/// Relay teardown: unlinks one persona from a relay (mailbox purge + routing shred) or
/// removes an entire exchange registration once no personas remain bound to it.
/// </summary>
public sealed class SqliteRelayDeletionWorkflow : IRelayDeletionWorkflow
{
    private static readonly byte[] DeleteAccountPopPrefix = "Percolator.DeleteAccount"u8.ToArray();

    private readonly IDbContextFactory<PercolatorDbContext> _dbFactory;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IRelayMailboxCapabilityStore _capabilityStore;
    private readonly IRelayAccountManagementClient _accountClient;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IEventPublisher _eventPublisher;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ILogger<SqliteRelayDeletionWorkflow> _logger;

    public SqliteRelayDeletionWorkflow(
        IDbContextFactory<PercolatorDbContext> dbFactory,
        IRelayDirectory relayDirectory,
        IRelayMailboxCapabilityStore capabilityStore,
        IRelayAccountManagementClient accountClient,
        ILocalIdentityKeyStore identityKeyStore,
        ICryptoEngine cryptoEngine,
        IEventPublisher eventPublisher,
        IDateTimeProvider timeProvider,
        ILogger<SqliteRelayDeletionWorkflow> logger)
    {
        _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _capabilityStore = capabilityStore ?? throw new ArgumentNullException(nameof(capabilityStore));
        _accountClient = accountClient ?? throw new ArgumentNullException(nameof(accountClient));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<DomainResult> UnlinkPersonaFromRelayAsync(
        PublicIdentityId personaId,
        PublicIdentityId relayId,
        bool purgeOrDeleteMailbox,
        CancellationToken ct = default)
    {
        if (!personaId.IsValid || !relayId.IsValid)
        {
            return DomainResult.Failure(new DomainError("INVALID_ARGUMENT", "Persona or relay id is not valid."));
        }

        var relayEntry = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(e => e.RelayIdentityId == relayId);
        var tokens = await _relayDirectory
            .GetMailboxTokensAsync(personaId, DeviceId.Primary, relayId, ct)
            .ConfigureAwait(false);

        if (purgeOrDeleteMailbox)
        {
            if (relayEntry is { IsLocalRelayHost: true })
            {
                try
                {
                    await _capabilityStore
                        .PurgeMailboxAsync(new RelayDeviceAccountId(personaId, DeviceId.Primary), ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Local mailbox purge failed for persona {PersonaId} on relay {RelayId}; continuing unlink", personaId, relayId);
                }
            }
            else if (tokens.IsSuccess && relayEntry != null)
            {
                try
                {
                    var timestamp = (ulong)_timeProvider.UtcNow.ToUnixTimeSeconds();
                    var signature = await BuildDeleteAccountPopSignatureAsync(personaId, timestamp, ct).ConfigureAwait(false);
                    if (signature != null)
                    {
                        var deleteResult = await _accountClient.DeleteAccountAsync(
                            relayEntry.Endpoint,
                            new RelayDeviceAccountId(personaId, DeviceId.Primary),
                            tokens.Value!.DrainToken,
                            timestamp,
                            signature,
                            ct).ConfigureAwait(false);
                        if (!deleteResult.IsSuccess)
                        {
                            _logger.LogWarning("Remote account deletion rejected for persona {PersonaId} on relay {Endpoint}: {Error}",
                                personaId, relayEntry.Endpoint.Value, deleteResult.Error.Description);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Remote account deletion failed for persona {PersonaId} on relay {RelayId}; continuing unlink", personaId, relayId);
                }
            }
        }

        var unlinkResult = await _relayDirectory
            .UnlinkIdentityAsync(relayId, personaId, DeviceId.Primary, ct)
            .ConfigureAwait(false);
        if (!unlinkResult.IsSuccess)
        {
            _logger.LogWarning("Relay directory unlink failed for persona {PersonaId} on relay {RelayId}: {Error}; continuing local shred",
                personaId, relayId, unlinkResult.Error.Description);
        }

        var guid = personaId.Value;
        var relayGuid = relayId.Value;
        var relayEndpoint = relayEntry?.Endpoint.Value;
        var relayIdString = relayGuid.ToString();
        var personaBytes = personaId.ToByteArray();

        List<Guid> channelGuids;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

            channelGuids = await db.ChatChannels
                .Where(c => c.OwnerIdentityId == guid && c.RelayIdentityId == relayGuid)
                .Select(c => c.Id)
                .ToListAsync(ct).ConfigureAwait(false);

            db.ChatMessages.RemoveRange(
                db.ChatMessages.Where(m => channelGuids.Contains(m.ChannelId)));
            db.ChatChannels.RemoveRange(
                db.ChatChannels.Where(c => channelGuids.Contains(c.Id)));

            // Drop the persona's member rows on groups hosted on this relay.
            var relayGroupIds = await db.ChatChannels
                .Where(c => c.Type == 1 && c.RelayIdentityId == relayGuid)
                .Select(c => c.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            if (relayGroupIds.Count > 0)
            {
                db.ChatChannelMembers.RemoveRange(
                    db.ChatChannelMembers.Where(m => m.MemberIdentityId == guid && relayGroupIds.Contains(m.ChannelId)));
            }

            db.VaultRatchetSessions.RemoveRange(
                db.VaultRatchetSessions.Where(s => s.OwnerIdentityId == guid && s.RelayIdentityId == relayGuid));
            db.VaultPendingHandshakes.RemoveRange(
                db.VaultPendingHandshakes.Where(h => h.RecipientIdentityId == guid && h.RelayIdentityId == relayGuid));
            db.OpsOutboxJobs.RemoveRange(
                db.OpsOutboxJobs.Where(j => j.OwnerIdentityId == guid &&
                    (j.TargetRelayIdentityId == relayGuid ||
                     (relayEndpoint != null && j.TargetRelayEndpoint == relayEndpoint))));
            db.VaultAuthCredentials.RemoveRange(
                db.VaultAuthCredentials.Where(a => a.OwnerIdentityId == guid && a.RelayIdentityId == relayGuid));
            db.PeerMailboxRouting.RemoveRange(
                db.PeerMailboxRouting.Where(r => r.OwnerIdentityId == guid && r.RelayIdentityId == relayGuid));
            db.PeerDeviceRegistrations.RemoveRange(
                db.PeerDeviceRegistrations.Where(r => r.OwnerIdentityId == guid && r.RelayIdentityId == relayGuid));
            db.RelayMailboxBindings.RemoveRange(
                db.RelayMailboxBindings.Where(b => b.RelayIdentityId == relayGuid && b.OwnerIdentityId == guid && b.DeviceId == DeviceId.Primary.Value));
            db.PendingMailboxRegistrations.RemoveRange(
                db.PendingMailboxRegistrations.Where(p => p.RelayId == relayIdString && p.ApplicantRoutingToken == personaBytes));
            db.LocalRelayAssociations.RemoveRange(
                db.LocalRelayAssociations.Where(a => a.RelayId == relayIdString && a.AuthorizedRoutingToken == personaBytes));

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Relay unlink shred failed for persona {PersonaId} on relay {RelayId}", personaId, relayId);
            return DomainResult.Failure(new DomainError("RELAY_UNLINK_FAILED", "Failed to unlink the relay."));
        }

        // Remote relays with no remaining mailbox bindings lose their registration too.
        if (relayEntry is { IsLocalRelayHost: false })
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var bindingsRemain = await db.RelayMailboxBindings
                .AnyAsync(b => b.RelayIdentityId == relayGuid, ct).ConfigureAwait(false);
            if (!bindingsRemain)
            {
                var deleteResult = await DeleteExchangeRegistrationAsync(relayId, ct).ConfigureAwait(false);
                if (!deleteResult.IsSuccess)
                {
                    _logger.LogWarning("Auto-delete of unbound remote relay {RelayId} failed: {Error}",
                        relayId, deleteResult.Error.Description);
                }
            }
        }

        await _eventPublisher.PublishAsync(new PersonaRelayUnlinkedEvent(
            personaId,
            relayId,
            channelGuids.Select(ChannelId.FromGuid).ToList(),
            _timeProvider.UtcNow), ct).ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async Task<DomainResult> DeleteExchangeRegistrationAsync(
        PublicIdentityId relayId, CancellationToken ct = default)
    {
        if (!relayId.IsValid)
        {
            return DomainResult.Failure(new DomainError("INVALID_ARGUMENT", "Relay id is not valid."));
        }

        var relayGuid = relayId.Value;
        var relayIdString = relayGuid.ToString();
        var relayBytes = relayId.ToByteArray();

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

            // Block deletion while any persona's mailbox is still bound to this relay.
            var stillBound = await db.RelayMailboxBindings
                .AnyAsync(b => b.RelayIdentityId == relayGuid, ct).ConfigureAwait(false);
            var relayEntry = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
                .FirstOrDefault(e => e.RelayIdentityId == relayId);
            var personasBound = relayEntry?.LinkedOwnerIdentityIds.Count > 0;
            if (stillBound || personasBound)
            {
                return DomainResult.Failure(new DomainError(
                    "RELAY_IN_USE", "Exchange is still bound to one or more personas; unlink them first."));
            }

            db.RelayMailboxBindings.RemoveRange(
                db.RelayMailboxBindings.Where(b => b.RelayIdentityId == relayGuid));
            db.RelayRegistrations.RemoveRange(
                db.RelayRegistrations.Where(r => r.RelayIdentityId == relayGuid));
            db.RelayServerSecretParams.RemoveRange(
                db.RelayServerSecretParams.Where(s => s.RelayIdentityId == relayGuid));
            db.RelayLedgerEpochs.RemoveRange(
                db.RelayLedgerEpochs.Where(e => e.RelayIdentityId == relayGuid));
            db.PendingMailboxRegistrations.RemoveRange(
                db.PendingMailboxRegistrations.Where(p => p.RelayId == relayIdString));
            db.LocalRelayAssociations.RemoveRange(
                db.LocalRelayAssociations.Where(a => a.RelayId == relayIdString));
            db.IdentityProfiles.RemoveRange(
                db.IdentityProfiles.Where(p => p.Id == relayGuid && p.Role == (int)IdentityRole.RelayHost));
            db.VaultIdentityKeys.RemoveRange(
                db.VaultIdentityKeys.Where(k => k.Id == relayGuid));
            db.IdentitySettings.RemoveRange(
                db.IdentitySettings.Where(s => s.IdentityId == relayBytes));

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exchange registration deletion failed for relay {RelayId}", relayId);
            return DomainResult.Failure(new DomainError("EXCHANGE_DELETE_FAILED", "Failed to delete the exchange."));
        }

        return DomainResult.Success();
    }

    private async Task<byte[]?> BuildDeleteAccountPopSignatureAsync(
        PublicIdentityId personaId, ulong timestampUnixSeconds, CancellationToken ct)
    {
        using var privateKey = await _identityKeyStore.GetIdentityPrivateKeyAsync(personaId, ct).ConfigureAwait(false);
        if (privateKey is null)
        {
            _logger.LogWarning("No identity private key for persona {PersonaId}; skipping remote account deletion signature", personaId);
            return null;
        }

        // "Percolator.DeleteAccount" || owner_identity_id(16) || timestamp_unix_seconds(be64)
        var message = new byte[DeleteAccountPopPrefix.Length + 16 + 8];
        DeleteAccountPopPrefix.CopyTo(message, 0);
        personaId.ToByteArray().CopyTo(message, DeleteAccountPopPrefix.Length);
        var timestampBytes = BitConverter.GetBytes(timestampUnixSeconds);
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(timestampBytes);
        }
        timestampBytes.CopyTo(message, DeleteAccountPopPrefix.Length + 16);

        return _cryptoEngine.SignEd25519(privateKey.Span, message);
    }
}
