namespace Percolator.Infrastructure.Persistence.Workflows;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Percolator.Application.Delivery.Ports;
using Percolator.Application.Identities;
using Percolator.Application.Session.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.Ports;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Infrastructure.Persistence.Entities;

/// <summary>
/// Atomic persona teardown: unlinks relay mailboxes (remote account deletion or local
/// purge), then shreds every row scoped to the persona in a single DB transaction.
/// </summary>
public sealed class SqlitePersonaDeletionWorkflow : IPersonaDeletionWorkflow
{
    private static readonly byte[] DeleteAccountPopPrefix = "Percolator.DeleteAccount"u8.ToArray();

    private readonly IDbContextFactory<PercolatorDbContext> _dbFactory;
    private readonly IRelayDirectory _relayDirectory;
    private readonly IRelayMailboxCapabilityStore _capabilityStore;
    private readonly IRelayAccountManagementClient _accountClient;
    private readonly IActiveIdentitySet _activeIdentitySet;
    private readonly ILocalIdentityKeyStore _identityKeyStore;
    private readonly ICryptoEngine _cryptoEngine;
    private readonly IDateTimeProvider _timeProvider;
    private readonly ILogger<SqlitePersonaDeletionWorkflow> _logger;

    public SqlitePersonaDeletionWorkflow(
        IDbContextFactory<PercolatorDbContext> dbFactory,
        IRelayDirectory relayDirectory,
        IRelayMailboxCapabilityStore capabilityStore,
        IRelayAccountManagementClient accountClient,
        IActiveIdentitySet activeIdentitySet,
        ILocalIdentityKeyStore identityKeyStore,
        ICryptoEngine cryptoEngine,
        IDateTimeProvider timeProvider,
        ILogger<SqlitePersonaDeletionWorkflow> logger)
    {
        _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
        _relayDirectory = relayDirectory ?? throw new ArgumentNullException(nameof(relayDirectory));
        _capabilityStore = capabilityStore ?? throw new ArgumentNullException(nameof(capabilityStore));
        _accountClient = accountClient ?? throw new ArgumentNullException(nameof(accountClient));
        _activeIdentitySet = activeIdentitySet ?? throw new ArgumentNullException(nameof(activeIdentitySet));
        _identityKeyStore = identityKeyStore ?? throw new ArgumentNullException(nameof(identityKeyStore));
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<DomainResult> DeletePersonaAsync(
        PublicIdentityId personaId,
        bool deleteRemoteRelayAccounts = true,
        CancellationToken ct = default)
    {
        if (!personaId.IsValid)
        {
            return DomainResult.Failure(new DomainError("PERSONA_INVALID", "Persona is not valid."));
        }

        await _activeIdentitySet.RemoveAsync(personaId, ct).ConfigureAwait(false);

        var linkedRelays = (await _relayDirectory.ListAsync(ct).ConfigureAwait(false))
            .Where(e => e.LinkedOwnerIdentityIds.Contains(personaId))
            .ToList();

        foreach (var entry in linkedRelays)
        {
            var tokens = await _relayDirectory
                .GetMailboxTokensAsync(personaId, DeviceId.Primary, entry.RelayIdentityId, ct)
                .ConfigureAwait(false);

            if (entry.IsLocalRelayHost)
            {
                try
                {
                    await _capabilityStore
                        .PurgeMailboxAsync(new RelayDeviceAccountId(personaId, DeviceId.Primary), ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Local mailbox purge failed for persona {PersonaId} on relay {RelayId}; continuing local shred", personaId, entry.RelayIdentityId);
                }
            }
            else if (deleteRemoteRelayAccounts && tokens.IsSuccess)
            {
                try
                {
                    var timestamp = (ulong)_timeProvider.UtcNow.ToUnixTimeSeconds();
                    var signature = await BuildDeleteAccountPopSignatureAsync(personaId, timestamp, ct).ConfigureAwait(false);
                    if (signature != null)
                    {
                        var deleteResult = await _accountClient.DeleteAccountAsync(
                            entry.Endpoint,
                            new RelayDeviceAccountId(personaId, DeviceId.Primary),
                            tokens.Value!.DrainToken,
                            timestamp,
                            signature,
                            ct).ConfigureAwait(false);
                        if (!deleteResult.IsSuccess)
                        {
                            _logger.LogWarning("Remote account deletion rejected for persona {PersonaId} on relay {Endpoint}: {Error}",
                                personaId, entry.Endpoint.Value, deleteResult.Error.Description);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Remote account deletion failed for persona {PersonaId} on relay {Endpoint}; continuing local shred", personaId, entry.Endpoint.Value);
                }
            }

            var unlinkResult = await _relayDirectory
                .UnlinkIdentityAsync(entry.RelayIdentityId, personaId, DeviceId.Primary, ct)
                .ConfigureAwait(false);
            if (!unlinkResult.IsSuccess)
            {
                _logger.LogWarning("Relay unlink failed for persona {PersonaId} on relay {RelayId}: {Error}; continuing local shred",
                    personaId, entry.RelayIdentityId, unlinkResult.Error.Description);
            }
        }

        var guid = personaId.Value;
        var bytes16 = personaId.ToByteArray();
        var deletedChannelCount = 0;

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

            var directChannelIds = await db.ChatChannels
                .Where(c => c.Type == ChatChannelTypes.Direct && c.OwnerIdentityId == guid)
                .Select(c => c.Id)
                .ToListAsync(ct).ConfigureAwait(false);

            var memberGroupIds = await db.ChatChannelMembers
                .Where(m => m.MemberIdentityId == guid)
                .Select(m => m.ChannelId)
                .ToListAsync(ct).ConfigureAwait(false);

            if (memberGroupIds.Count > 0)
            {
                var personaMemberRows = db.ChatChannelMembers.Where(m => m.MemberIdentityId == guid);
                db.ChatChannelMembers.RemoveRange(personaMemberRows);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            // A group is orphaned once no remaining member maps to a local persona profile.
            var survivingGroupIds = await db.ChatChannelMembers
                .Where(m => memberGroupIds.Contains(m.ChannelId))
                .Join(
                    db.IdentityProfiles.Where(p => p.Role == (int)IdentityRole.UserPersona),
                    m => m.MemberIdentityId,
                    p => p.Id,
                    (m, p) => m.ChannelId)
                .Distinct()
                .ToListAsync(ct).ConfigureAwait(false);
            var orphaned = memberGroupIds.Except(survivingGroupIds).ToList();

            var allDeletedChannelIds = directChannelIds.Concat(orphaned).ToList();
            deletedChannelCount = allDeletedChannelIds.Count;

            db.ChatMessages.RemoveRange(
                db.ChatMessages.Where(m => allDeletedChannelIds.Contains(m.ChannelId)));
            db.ChatChannels.RemoveRange(
                db.ChatChannels.Where(c => allDeletedChannelIds.Contains(c.Id)));

            if (orphaned.Count > 0)
            {
                db.VaultGroupCredentials.RemoveRange(
                    db.VaultGroupCredentials.Where(g => orphaned.Contains(g.ChannelId)));
                db.VaultSenderKeyRecords.RemoveRange(
                    db.VaultSenderKeyRecords.Where(s => orphaned.Contains(s.ChannelId)));
                db.VaultSenderKeyDistributions.RemoveRange(
                    db.VaultSenderKeyDistributions.Where(s => orphaned.Contains(s.ChannelId)));
                db.ChatUnknownGroupMessages.RemoveRange(
                    db.ChatUnknownGroupMessages.Where(m => orphaned.Contains(m.ChannelId)));
            }

            db.ChatGroupInvitations.RemoveRange(
                db.ChatGroupInvitations.Where(i => i.RecipientIdentityId == guid));
            db.PeerIntroductionConsents.RemoveRange(
                db.PeerIntroductionConsents.Where(c => c.LocalIdentityId == bytes16));
            db.VaultRatchetSessions.RemoveRange(
                db.VaultRatchetSessions.Where(s => s.OwnerIdentityId == guid));
            db.VaultPendingHandshakes.RemoveRange(
                db.VaultPendingHandshakes.Where(h => h.RecipientIdentityId == guid));
            db.VaultAuthCredentials.RemoveRange(
                db.VaultAuthCredentials.Where(a => a.OwnerIdentityId == guid));
            db.OpsOutboxJobs.RemoveRange(
                db.OpsOutboxJobs.Where(j => j.OwnerIdentityId == guid));
            db.OpsPendingIngressEnvelopes.RemoveRange(
                db.OpsPendingIngressEnvelopes.Where(e => e.OwnerIdentityId == guid));

            db.PeerContacts.RemoveRange(
                db.PeerContacts.Where(c => c.OwnerIdentityId == guid));
            db.PeerIdentityKeyPins.RemoveRange(
                db.PeerIdentityKeyPins.Where(p => p.OwnerIdentityId == guid));
            db.PeerProfiles.RemoveRange(
                db.PeerProfiles.Where(p => p.OwnerIdentityId == guid));
            db.PeerProfileSnapshots.RemoveRange(
                db.PeerProfileSnapshots.Where(p => p.OwnerIdentityId == guid));
            db.PeerMailboxRouting.RemoveRange(
                db.PeerMailboxRouting.Where(r => r.OwnerIdentityId == guid));
            db.PeerDeviceRegistrations.RemoveRange(
                db.PeerDeviceRegistrations.Where(r => r.OwnerIdentityId == guid));

            db.FilterPolicies.RemoveRange(
                db.FilterPolicies.Where(f => f.OwnerId == bytes16));

            var personaTransferIds = (await db.TransferSessionTransportContexts
                    .Where(t => t.LocalIdentityId == bytes16)
                    .Select(t => t.TransferId)
                    .ToListAsync(ct).ConfigureAwait(false))
                .Concat((await db.TransferSessions
                    .Where(t => t.InitiatorId == bytes16)
                    .Select(t => t.TransferId)
                    .ToListAsync(ct).ConfigureAwait(false)))
                .Distinct()
                .ToList();

            if (personaTransferIds.Count > 0)
            {
                db.TransferSessionTransportContexts.RemoveRange(
                    db.TransferSessionTransportContexts.Where(t => personaTransferIds.Contains(t.TransferId)));
                db.TransferSessionCertificates.RemoveRange(
                    db.TransferSessionCertificates.Where(t => personaTransferIds.Contains(t.TransferId)));
                db.TransferSessions.RemoveRange(
                    db.TransferSessions.Where(t => personaTransferIds.Contains(t.TransferId)));
            }

            db.VaultIdentityKeys.RemoveRange(
                db.VaultIdentityKeys.Where(k => k.Id == guid));
            db.IdentityProfiles.RemoveRange(
                db.IdentityProfiles.Where(p => p.Id == guid));
            db.IdentitySettings.RemoveRange(
                db.IdentitySettings.Where(s => s.IdentityId == bytes16));

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Persona deletion transaction failed for {PersonaId}", personaId);
            return DomainResult.Failure(new DomainError("PERSONA_DELETE_FAILED", "Failed to delete the persona."));
        }

        _logger.LogInformation("Persona {PersonaId} deleted: {RelayCount} relay links torn down, {ChannelCount} channels shredded",
            personaId, linkedRelays.Count, deletedChannelCount);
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
