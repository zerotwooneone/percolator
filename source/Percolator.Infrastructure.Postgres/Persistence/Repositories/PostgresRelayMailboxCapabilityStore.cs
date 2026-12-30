namespace Percolator.Infrastructure.Postgres.Persistence.Repositories;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Postgres.Persistence.Entities;

/// <summary>
/// PostgreSQL-backed relay mailbox capability store and single durable message queue.
/// Persists account-device registrations (<c>(OwnerIdentityId, DeviceId, RegistrationId)</c>),
/// the authorized delivery-token ring (cap 10), and queued sealed envelopes.
/// Live stream subscriptions are transient and delegated to the injected
/// <see cref="IMailboxNotificationBroker"/>.
/// Secret-token comparisons always run via <see cref="CryptographicOperations.FixedTimeEquals"/>
/// after loading rows — never inside SQL. Queued-envelope expiry is enforced on read
/// (filters <c>expires_at_utc</c>, quota counts unexpired rows only) and physically by
/// the hosted <c>RelayQueuedEnvelopePruner</c> sweep.
/// </summary>
public sealed class PostgresRelayMailboxCapabilityStore : IRelayMailboxCapabilityStore
{
    private const int AuthorizedTokenRingCapacity = 10;

    private readonly IDbContextFactory<PercolatorRelayDbContext> _contextFactory;
    private readonly IDateTimeProvider _timeProvider;
    private readonly IMailboxNotificationBroker _broker;
    private readonly ILogger<PostgresRelayMailboxCapabilityStore> _logger;
    private readonly SemaphoreSlim _enqueueLock = new(1, 1);
    private readonly SemaphoreSlim _registerLock = new(1, 1);

    public PostgresRelayMailboxCapabilityStore(
        IDbContextFactory<PercolatorRelayDbContext> contextFactory,
        IDateTimeProvider timeProvider,
        IMailboxNotificationBroker broker,
        ILogger<PostgresRelayMailboxCapabilityStore> logger)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _broker = broker ?? throw new ArgumentNullException(nameof(broker));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private static byte[] ToAccountKey(RelayDeviceAccountId account)
    {
        var key = new byte[20];
        account.OwnerIdentityId.ToByteArray().CopyTo(key, 0);
        BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(16, 4), account.DeviceId.Value);
        return key;
    }

    public async ValueTask RegisterAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        DrainToken drainToken,
        CancellationToken ct = default)
    {
        var result = await RegisterVerifiedAsync(account, deliveryToken, drainToken, null, ct)
            .ConfigureAwait(false);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error.Description);
        }
    }

    public ValueTask<DomainResult> RegisterVerifiedAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        DrainToken drainToken,
        DrainToken? existingDrainToken = null,
        CancellationToken ct = default)
        => RegisterDeviceAsync(account, new RegistrationId(1u), deliveryToken, drainToken, existingDrainToken, null, ct);

    public async ValueTask<DomainResult> RegisterDeviceAsync(
        RelayDeviceAccountId account,
        RegistrationId registrationId,
        DeliveryToken accountUak,
        DrainToken drainToken,
        DrainToken? existingDrainToken = null,
        IdentityKey? identityKey = null,
        CancellationToken ct = default)
    {
        if (!registrationId.IsValid)
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_REGISTRATION_ID", "Registration id must be in range 1..16383."));
        }

        await _registerLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var routing = ToAccountKey(account);
            var ownerGuid = account.OwnerIdentityId.Value;

            var accountCapabilities = await db.RelayMailboxCapabilities
                .Where(c => c.OwnerIdentityId == ownerGuid)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var capability = accountCapabilities.FirstOrDefault(c => c.DeviceId == account.DeviceId.Value);
            // Delivery and drain tokens persist only as SHA-256 digests — a read-only
            // dump must not yield a usable credential (§3.1 of postgres-sql.md).
            var uakDigest = SHA256.HashData(accountUak.Span);
            var drainBytes = SHA256.HashData(drainToken.Span);
            var identityKeyBytes = identityKey is null ? Array.Empty<byte>() : identityKey.Span.ToArray();
            var isNew = false;

            if (capability == null)
            {
                // Secondary device rows are created exclusively through LinkDeviceAsync.
                // A bare RegisterDeviceAsync for an unseen non-primary device injects an
                // unauthorized (OwnerIdentityId, DeviceId) binding that the account-wide
                // UAK propagation below would arm with a caller-chosen delivery token —
                // bypassing LinkDevice, GetDeviceProvisioningCode, and the device cap.
                if (account.DeviceId != DeviceId.Primary)
                {
                    return DomainResult.Failure(new DomainError(
                        "SECONDARY_DEVICE_REQUIRES_LINK",
                        "Secondary devices must be provisioned through LinkDevice."));
                }

                // The account already has rows: a fresh primary claim must present the
                // account identity key pinned at first claim — a different key is a
                // mailbox hijack. Rows predating IK pinning carry no key and stay open.
                var pinnedIdentityKey = accountCapabilities
                    .FirstOrDefault(c => c.IdentityKey.Length > 0)?.IdentityKey;
                if (pinnedIdentityKey != null &&
                    (identityKey == null ||
                     !CryptographicOperations.FixedTimeEquals(pinnedIdentityKey, identityKey.Span)))
                {
                    return DomainResult.Failure(new DomainError(
                        "MAILBOX_OWNERSHIP_MISMATCH",
                        "Cannot claim mailbox on an occupied account without the pinned account identity key."));
                }
            }

            if (capability == null)
            {
                // First registration: atomic insert-if-absent — a racing relay
                // instance can materialize the row between our read and a naive
                // Add (cross-instance 23505 window, §3.3 of postgres-sql.md).
                var inserted = await db.Database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO relay_mailbox_capabilities
                        (routing_token, owner_identity_id, device_id, registration_id, delivery_token, drain_token, identity_key)
                    VALUES ({routing}, {ownerGuid}, {(long)account.DeviceId.Value}, {(long)registrationId.Value},
                            {uakDigest}, {drainBytes}, {identityKeyBytes})
                    ON CONFLICT (routing_token) DO NOTHING
                    """).ConfigureAwait(false);

                if (inserted > 0)
                {
                    isNew = true;
                    capability = new RelayMailboxCapabilityEntity
                    {
                        RoutingToken = routing,
                        OwnerIdentityId = ownerGuid,
                        DeviceId = account.DeviceId.Value,
                        RegistrationId = registrationId.Value,
                        DeliveryToken = uakDigest,
                        DrainToken = drainBytes,
                        IdentityKey = identityKeyBytes
                    };
                    accountCapabilities.Add(capability);
                }
                else
                {
                    // Lost the first-registration race — the winner's row is now
                    // persisted; run the ownership check against the stored token
                    // before overwriting, via a tracked read.
                    capability = await db.RelayMailboxCapabilities
                        .FirstAsync(c => c.RoutingToken == routing, ct)
                        .ConfigureAwait(false);
                    accountCapabilities.Add(capability);
                }
            }

            if (!isNew)
            {
                if (capability.DrainToken.Length > 0)
                {
                    bool drainTokenMatches =
                        CryptographicOperations.FixedTimeEquals(capability.DrainToken, drainBytes);

                    bool existingDrainTokenMatches = existingDrainToken != null &&
                        CryptographicOperations.FixedTimeEquals(capability.DrainToken, SHA256.HashData(existingDrainToken.Span));

                    if (!drainTokenMatches && !existingDrainTokenMatches)
                    {
                        // A PoP re-claim on an occupied ACI must present the identity
                        // key pinned at first claim — a fresh PoP under a different
                        // IK is an attempted mailbox hijack.
                        bool ikMatches = identityKey != null &&
                            capability.IdentityKey.Length > 0 &&
                            CryptographicOperations.FixedTimeEquals(capability.IdentityKey, identityKey.Span);
                        if (!ikMatches)
                        {
                            return DomainResult.Failure(new DomainError(
                                "MAILBOX_OWNERSHIP_MISMATCH", "Cannot overwrite existing mailbox without valid drain token."));
                        }
                    }
                }

                capability.OwnerIdentityId = ownerGuid;
                capability.DeviceId = account.DeviceId.Value;
                capability.RegistrationId = registrationId.Value;
                capability.DeliveryToken = uakDigest;
                capability.DrainToken = drainBytes;
                if (capability.IdentityKey.Length == 0 && identityKey != null)
                {
                    capability.IdentityKey = identityKeyBytes;
                }
            }

            // Propagate account-wide UAK rotation across all registered device rows for this account.
            foreach (var deviceRow in accountCapabilities)
            {
                deviceRow.DeliveryToken = uakDigest;
                await AppendAuthorizedTokenAsync(db, deviceRow.RoutingToken, uakDigest, ct).ConfigureAwait(false);
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return DomainResult.Success();
        }
        finally
        {
            _registerLock.Release();
        }
    }

    public async ValueTask<DomainResult> LinkDeviceAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId newDeviceId,
        RegistrationId newRegistrationId,
        DrainToken newDrainToken,
        int maxDevicesPerAccount,
        CancellationToken ct = default)
    {
        if (!newRegistrationId.IsValid)
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_REGISTRATION_ID", "Registration id must be in range 1..16383."));
        }

        await _registerLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var ownerGuid = ownerIdentityId.Value;

            var existingDevices = await db.RelayMailboxCapabilities
                .Where(c => c.OwnerIdentityId == ownerGuid)
                .OrderBy(c => c.DeviceId)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var primary = existingDevices.FirstOrDefault(c => c.DeviceId == DeviceId.Primary.Value)
                ?? existingDevices.FirstOrDefault();
            if (primary == null || primary.DeliveryToken.Length == 0)
            {
                return DomainResult.Failure(new DomainError(
                    "ACCOUNT_NOT_REGISTERED", "Cannot link a secondary device before a primary device is registered."));
            }

            // The device cap is enforced inside the register lock — an endpoint-level
            // count check alone is a TOCTOU race between concurrent LinkDevice calls.
            // Re-linking an already-registered device id stays permitted at the cap.
            var existing = existingDevices.FirstOrDefault(c => c.DeviceId == newDeviceId.Value);
            if (existing == null && existingDevices.Count >= maxDevicesPerAccount)
            {
                return DomainResult.Failure(new DomainError(
                    "DEVICE_LIMIT_REACHED", "Account has reached the maximum number of linked devices."));
            }

            var newAccount = new RelayDeviceAccountId(ownerIdentityId, newDeviceId);
            var routing = ToAccountKey(newAccount);
            // primary.DeliveryToken already holds the at-rest digest — propagate as-is.
            var uakDigest = primary.DeliveryToken.ToArray();
            var drainBytes = SHA256.HashData(newDrainToken.Span);
            if (existing == null)
            {
                // Atomic insert-if-absent — same cross-instance 23505 window as
                // RegisterDeviceAsync (§3.3 of postgres-sql.md).
                var inserted = await db.Database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO relay_mailbox_capabilities
                        (routing_token, owner_identity_id, device_id, registration_id, delivery_token, drain_token, identity_key)
                    VALUES ({routing}, {ownerGuid}, {(long)newDeviceId.Value}, {(long)newRegistrationId.Value},
                            {uakDigest}, {drainBytes}, {primary.IdentityKey})
                    ON CONFLICT (routing_token) DO NOTHING
                    """).ConfigureAwait(false);

                if (inserted == 0)
                {
                    // Concurrent link won the row — tracked re-read, then update in place.
                    existing = await db.RelayMailboxCapabilities
                        .FirstAsync(c => c.RoutingToken == routing, ct)
                        .ConfigureAwait(false);
                    existing.RegistrationId = newRegistrationId.Value;
                    existing.DeliveryToken = uakDigest;
                    existing.DrainToken = drainBytes;
                }
            }
            else
            {
                existing.RegistrationId = newRegistrationId.Value;
                existing.DeliveryToken = uakDigest;
                existing.DrainToken = drainBytes;
            }

            if (existing != null && existing.IdentityKey.Length == 0)
            {
                existing.IdentityKey = primary.IdentityKey;
            }

            await AppendAuthorizedTokenAsync(db, routing, uakDigest, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return DomainResult.Success();
        }
        finally
        {
            _registerLock.Release();
        }
    }

    public async ValueTask<DomainResult> UnlinkDeviceAsync(
        RelayDeviceAccountId account,
        CancellationToken ct = default)
    {
        await _registerLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var routing = ToAccountKey(account);
            await db.RelayQueuedEnvelopes
                .Where(e => e.RoutingToken == routing)
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);
            await db.RelayMailboxAuthorizedTokens
                .Where(t => t.RoutingToken == routing)
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);
            await db.RelayMailboxCapabilities
                .Where(c => c.RoutingToken == routing)
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);
            return DomainResult.Success();
        }
        finally
        {
            _registerLock.Release();
        }
    }

    public async ValueTask<IReadOnlyList<(DeviceId DeviceId, RegistrationId RegistrationId)>> ListDevicesAsync(
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ownerGuid = ownerIdentityId.Value;
        var rows = await db.RelayMailboxCapabilities
            .AsNoTracking()
            .Where(c => c.OwnerIdentityId == ownerGuid)
            .OrderBy(c => c.DeviceId)
            .Select(c => new { c.DeviceId, c.RegistrationId })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows
            .Select(r => (new DeviceId(r.DeviceId), new RegistrationId(r.RegistrationId)))
            .ToArray();
    }

    public async ValueTask DeleteAccountAsync(
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default)
    {
        await _registerLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var ownerGuid = ownerIdentityId.Value;
            var routings = await db.RelayMailboxCapabilities
                .AsNoTracking()
                .Where(c => c.OwnerIdentityId == ownerGuid)
                .Select(c => c.RoutingToken)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            await db.RelayQueuedEnvelopes
                .Where(e => e.OwnerIdentityId == ownerGuid)
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);

            foreach (var routing in routings)
            {
                await db.RelayMailboxAuthorizedTokens
                    .Where(t => t.RoutingToken == routing)
                    .ExecuteDeleteAsync(ct)
                    .ConfigureAwait(false);
            }

            await db.RelayMailboxCapabilities
                .Where(c => c.OwnerIdentityId == ownerGuid)
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _registerLock.Release();
        }
    }

    public async ValueTask<bool> VerifyDeliveryTokenAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        CancellationToken ct = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var routing = ToAccountKey(account);
        var capability = await db.RelayMailboxCapabilities
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.RoutingToken == routing, ct)
            .ConfigureAwait(false);

        if (capability == null)
        {
            return false;
        }

        return await VerifyUakAgainstCapabilityAsync(db, capability, deliveryToken, ct).ConfigureAwait(false);
    }

    public async ValueTask<bool> VerifyDrainTokenAsync(
        RelayDeviceAccountId account,
        DrainToken drainToken,
        CancellationToken ct = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var routing = ToAccountKey(account);
        var capability = await db.RelayMailboxCapabilities
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.RoutingToken == routing, ct)
            .ConfigureAwait(false);

        if (capability == null)
        {
            return false;
        }

        return capability.DrainToken.Length > 0 &&
            CryptographicOperations.FixedTimeEquals(capability.DrainToken, SHA256.HashData(drainToken.Span));
    }

    public async ValueTask EnqueueEnvelopeAsync(
        RelayDeviceAccountId account,
        RelayQueuedEnvelopeRecord envelope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var routing = ToAccountKey(account);
        var entity = new RelayQueuedEnvelopeEntity
        {
            QueueId = envelope.QueueId.Value,
            RoutingToken = routing,
            OwnerIdentityId = account.OwnerIdentityId.Value,
            DeviceId = account.DeviceId.Value,
            EnvelopePayload = envelope.EnvelopePayload.ToArray(),
            EnvelopeType = envelope.EnvelopeType,
            EnqueuedAtUtc = envelope.EnqueuedAtUtc,
            ExpiresAtUtc = envelope.EnqueuedAtUtc + RelayMailboxDefaults.DefaultEnvelopeTtl
        };

        await _enqueueLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            db.RelayQueuedEnvelopes.Add(entity);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _enqueueLock.Release();
        }

        _broker.Publish(account, envelope);
    }

    public async ValueTask<DomainResult> EnqueueEnvelopeAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        MailboxEnvelope envelope,
        long maxMailboxBytes,
        CancellationToken ct = default)
    {
        bool isAuthorized = await VerifyDeliveryTokenAsync(account, deliveryToken, ct).ConfigureAwait(false);
        if (!isAuthorized)
        {
            return DomainResult.Failure(new DomainError("PERMISSION_DENIED", "Invalid delivery token capability."));
        }

        var routing = ToAccountKey(account);
        var now = _timeProvider.UtcNow;
        RelayQueuedEnvelopeRecord record;
        await _enqueueLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var existingBytes = await GetActiveQueuedBytesAsync(db, routing, now, ct).ConfigureAwait(false);
            if (existingBytes + envelope.Ciphertext.Length > maxMailboxBytes)
            {
                return DomainResult.Failure(new DomainError("MAILBOX_QUOTA_EXCEEDED", "Envelope size exceeds relay mailbox quota."));
            }

            record = new RelayQueuedEnvelopeRecord(
                MailboxQueueId.Parse(Guid.NewGuid().ToString("N")),
                envelope.Ciphertext.ToArray(),
                envelope.EnqueuedAtUtc,
                1u);


            db.RelayQueuedEnvelopes.Add(new RelayQueuedEnvelopeEntity
            {
                QueueId = record.QueueId.Value,
                RoutingToken = routing,
                OwnerIdentityId = account.OwnerIdentityId.Value,
                DeviceId = account.DeviceId.Value,
                EnvelopePayload = record.EnvelopePayload.ToArray(),
                EnvelopeType = 1u,
                EnqueuedAtUtc = record.EnqueuedAtUtc,
                ExpiresAtUtc = envelope.ExpiresAtUtc
            });

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _enqueueLock.Release();
        }

        _broker.Publish(account, record);
        return DomainResult.Success();
    }

    public async ValueTask<DomainResult<MismatchedDeviceSet?>> EnqueueAuthenticatedInitialAsync(
        RelayDeviceAccountId account,
        RegistrationId expectedRegistrationId,
        MailboxEnvelope envelope,
        uint envelopeType,
        long maxMailboxBytes,
        CancellationToken ct = default)
    {
        if (envelopeType is not (1u or 2u))
        {
            return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                "INVALID_ENVELOPE_TYPE", "Envelope type must be 1 (UNIDENTIFIED_SENDER) or 2 (PLAINTEXT_CONTENT)."));
        }

        var routing = ToAccountKey(account);
        var ownerGuid = account.OwnerIdentityId.Value;
        var now = _timeProvider.UtcNow;
        RelayQueuedEnvelopeRecord record;

        await _enqueueLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

            var registered = await db.RelayMailboxCapabilities
                .AsNoTracking()
                .Where(c => c.OwnerIdentityId == ownerGuid)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            if (registered.Count == 0)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "MAILBOX_NOT_FOUND", "Recipient mailbox not found."));
            }

            var targetCap = registered.FirstOrDefault(c => c.DeviceId == account.DeviceId.Value);
            if (targetCap == null)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                var mismatch = new MismatchedDeviceSet(
                    account.OwnerIdentityId,
                    registered.Select(c => new DeviceId(c.DeviceId)).ToArray(),
                    new[] { account.DeviceId },
                    Array.Empty<DeviceId>());
                return DomainResult<MismatchedDeviceSet?>.Success(mismatch);
            }

            if (targetCap.RegistrationId != expectedRegistrationId.Value)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                var mismatch = new MismatchedDeviceSet(
                    account.OwnerIdentityId,
                    Array.Empty<DeviceId>(),
                    Array.Empty<DeviceId>(),
                    new[] { account.DeviceId });
                return DomainResult<MismatchedDeviceSet?>.Success(mismatch);
            }

            var existingBytes = await GetActiveQueuedBytesAsync(db, routing, now, ct).ConfigureAwait(false);
            if (existingBytes + envelope.Ciphertext.Length > maxMailboxBytes)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "MAILBOX_QUOTA_EXCEEDED", "Envelope size exceeds relay mailbox quota."));
            }

            record = new RelayQueuedEnvelopeRecord(
                MailboxQueueId.Parse(envelope.Id.Value.ToString("N")),
                envelope.Ciphertext.ToArray(),
                envelope.EnqueuedAtUtc,
                envelopeType);


            db.RelayQueuedEnvelopes.Add(new RelayQueuedEnvelopeEntity
            {
                QueueId = record.QueueId.Value,
                RoutingToken = routing,
                OwnerIdentityId = ownerGuid,
                DeviceId = account.DeviceId.Value,
                EnvelopePayload = record.EnvelopePayload.ToArray(),
                EnvelopeType = envelopeType,
                EnqueuedAtUtc = record.EnqueuedAtUtc,
                ExpiresAtUtc = envelope.ExpiresAtUtc
            });

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _enqueueLock.Release();
        }

        _broker.Publish(account, record);
        return DomainResult<MismatchedDeviceSet?>.Success(null);
    }

    public async ValueTask<DomainResult<MismatchedDeviceSet?>> EnqueueMultiDeviceAsync(
        PublicIdentityId targetIdentityId,
        DeliveryToken? presentedUak,
        bool authorizedByGroupToken,
        IReadOnlyDictionary<DeviceId, (RegistrationId RegistrationId, MailboxEnvelope Envelope)> deviceEnvelopes,
        uint envelopeType,
        long maxMailboxBytes,
        bool ephemeral,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(deviceEnvelopes);
        if (envelopeType is not (1u or 2u))
        {
            return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                "INVALID_ENVELOPE_TYPE", "Envelope type must be 1 (UNIDENTIFIED_SENDER) or 2 (PLAINTEXT_CONTENT)."));
        }

        var ownerGuid = targetIdentityId.Value;
        var now = _timeProvider.UtcNow;
        var toNotify = new List<(RelayDeviceAccountId Account, RelayQueuedEnvelopeRecord Record)>(deviceEnvelopes.Count);

        await _enqueueLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

            var registered = await db.RelayMailboxCapabilities
                .AsNoTracking()
                .Where(c => c.OwnerIdentityId == ownerGuid)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            if (registered.Count == 0)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                    "MAILBOX_NOT_FOUND", "Recipient mailbox not found."));
            }

            if (!authorizedByGroupToken)
            {
                if (presentedUak == null)
                {
                    await tx.RollbackAsync(ct).ConfigureAwait(false);
                    return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                        "DELIVERY_TOKEN_INVALID", "Delivery token UAK is required."));
                }

                bool uakMatched = false;
                foreach (var cap in registered)
                {
                    if (await VerifyUakAgainstCapabilityAsync(db, cap, presentedUak, ct).ConfigureAwait(false))
                    {
                        uakMatched = true;
                        break;
                    }
                }

                if (!uakMatched)
                {
                    await tx.RollbackAsync(ct).ConfigureAwait(false);
                    return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                        "DELIVERY_TOKEN_INVALID", "Invalid delivery token capability."));
                }
            }

            var expectedMap = deviceEnvelopes.ToDictionary(kv => kv.Key, kv => kv.Value.RegistrationId);
            var mismatch = ComputeMismatch(targetIdentityId, registered, expectedMap);
            if (mismatch != null)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return DomainResult<MismatchedDeviceSet?>.Success(mismatch);
            }

            if (ephemeral)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                foreach (var (deviceId, (_, env)) in deviceEnvelopes)
                {
                    var account = new RelayDeviceAccountId(targetIdentityId, deviceId);
                    var record = new RelayQueuedEnvelopeRecord(
                        MailboxQueueId.Parse(env.Id.Value.ToString("N")),
                        env.Ciphertext.ToArray(),
                        env.EnqueuedAtUtc,
                        envelopeType);
                    toNotify.Add((account, record));
                }
            }
            else
            {
                foreach (var (deviceId, (_, env)) in deviceEnvelopes)
                {
                    var account = new RelayDeviceAccountId(targetIdentityId, deviceId);
                    var routing = ToAccountKey(account);
                    var existingBytes = await GetActiveQueuedBytesAsync(db, routing, now, ct).ConfigureAwait(false);
                    if (existingBytes + env.Ciphertext.Length > maxMailboxBytes)
                    {
                        await tx.RollbackAsync(ct).ConfigureAwait(false);
                        return DomainResult<MismatchedDeviceSet?>.Failure(new DomainError(
                            "MAILBOX_QUOTA_EXCEEDED", "Envelope size exceeds relay mailbox quota."));
                    }

                    var record = new RelayQueuedEnvelopeRecord(
                        MailboxQueueId.Parse(env.Id.Value.ToString("N")),
                        env.Ciphertext.ToArray(),
                        env.EnqueuedAtUtc,
                        envelopeType);


                    db.RelayQueuedEnvelopes.Add(new RelayQueuedEnvelopeEntity
                    {
                        QueueId = record.QueueId.Value,
                        RoutingToken = routing,
                        OwnerIdentityId = ownerGuid,
                        DeviceId = deviceId.Value,
                        EnvelopePayload = record.EnvelopePayload.ToArray(),
                        EnvelopeType = envelopeType,
                        EnqueuedAtUtc = record.EnqueuedAtUtc,
                        ExpiresAtUtc = env.ExpiresAtUtc
                    });

                    toNotify.Add((account, record));
                }

                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _enqueueLock.Release();
        }

        foreach (var (account, record) in toNotify)
        {
            _broker.Publish(account, record);
        }

        return DomainResult<MismatchedDeviceSet?>.Success(null);
    }

    public async ValueTask<DomainResult<MultiRecipientEnqueueOutcome>> EnqueueMultiRecipientAsync(
        IReadOnlyList<MultiRecipientMailboxItem> recipients,
        long maxMailboxBytes,
        bool ephemeral,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(recipients);

        // Reject duplicate (RecipientId, DeviceId) pairs before touching the store.
        var seenPairs = new HashSet<(PublicIdentityId, DeviceId)>();
        foreach (var item in recipients)
        {
            foreach (var deviceId in item.ExpectedDevices.Keys)
            {
                if (!seenPairs.Add((item.RecipientId, deviceId)))
                {
                    return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError(
                        "DUPLICATE_MRM_RECIPIENT",
                        $"Multi-recipient message contains duplicate entry for {item.RecipientId}:{deviceId.Value}."));
                }
            }
        }

        var now = _timeProvider.UtcNow;
        var mismatches = new List<MismatchedDeviceSet>();
        var unregistered = new List<PublicIdentityId>();
        var resolvedItems = new List<MultiRecipientMailboxItem>(recipients.Count);
        var toNotify = new List<(RelayDeviceAccountId Account, RelayQueuedEnvelopeRecord Record)>();

        await _enqueueLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

            foreach (var item in recipients)
            {
                var ownerGuid = item.RecipientId.Value;
                var registered = await db.RelayMailboxCapabilities
                    .AsNoTracking()
                    .Where(c => c.OwnerIdentityId == ownerGuid)
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                if (registered.Count == 0)
                {
                    unregistered.Add(item.RecipientId);
                    continue;
                }

                var mismatch = ComputeMismatch(item.RecipientId, registered, item.ExpectedDevices);
                if (mismatch != null)
                {
                    mismatches.Add(mismatch);
                }
                else
                {
                    resolvedItems.Add(item);
                }
            }

            if (mismatches.Count > 0)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return DomainResult<MultiRecipientEnqueueOutcome>.Success(
                    new MultiRecipientEnqueueOutcome(mismatches, unregistered));
            }

            if (ephemeral)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                foreach (var item in resolvedItems)
                {
                    foreach (var deviceId in item.ExpectedDevices.Keys)
                    {
                        var account = new RelayDeviceAccountId(item.RecipientId, deviceId);
                        var record = new RelayQueuedEnvelopeRecord(
                            MailboxQueueId.Parse(Guid.NewGuid().ToString("N")),
                            item.ReceivedMessageBytes.ToArray(),
                            item.EnqueuedAtUtc,
                            1u);
                        toNotify.Add((account, record));
                    }
                }
            }
            else
            {
                foreach (var item in resolvedItems)
                {
                    var payloadBytes = item.ReceivedMessageBytes.ToArray();
                    foreach (var deviceId in item.ExpectedDevices.Keys)
                    {
                        var account = new RelayDeviceAccountId(item.RecipientId, deviceId);
                        var routing = ToAccountKey(account);
                        var existingBytes = await GetActiveQueuedBytesAsync(db, routing, now, ct).ConfigureAwait(false);
                        if (existingBytes + payloadBytes.Length > maxMailboxBytes)
                        {
                            await tx.RollbackAsync(ct).ConfigureAwait(false);
                            return DomainResult<MultiRecipientEnqueueOutcome>.Failure(new DomainError(
                                "MAILBOX_QUOTA_EXCEEDED", "Envelope size exceeds relay mailbox quota."));
                        }

                        var record = new RelayQueuedEnvelopeRecord(
                            MailboxQueueId.Parse(Guid.NewGuid().ToString("N")),
                            payloadBytes,
                            item.EnqueuedAtUtc,
                            1u);


                        db.RelayQueuedEnvelopes.Add(new RelayQueuedEnvelopeEntity
                        {
                            QueueId = record.QueueId.Value,
                            RoutingToken = routing,
                            OwnerIdentityId = item.RecipientId.Value,
                            DeviceId = deviceId.Value,
                            EnvelopePayload = payloadBytes,
                            EnvelopeType = 1u,
                            EnqueuedAtUtc = record.EnqueuedAtUtc,
                            ExpiresAtUtc = item.ExpiresAtUtc
                        });

                        toNotify.Add((account, record));
                    }
                }

                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _enqueueLock.Release();
        }

        foreach (var (account, record) in toNotify)
        {
            _broker.Publish(account, record);
        }

        return DomainResult<MultiRecipientEnqueueOutcome>.Success(
            new MultiRecipientEnqueueOutcome(Array.Empty<MismatchedDeviceSet>(), unregistered));
    }

    public async ValueTask<IReadOnlyList<RelayQueuedEnvelopeRecord>> GetEnvelopesAsync(
        RelayDeviceAccountId account,
        CancellationToken ct = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var routing = ToAccountKey(account);
        var now = _timeProvider.UtcNow;
        var rows = await db.RelayQueuedEnvelopes
            .AsNoTracking()
            .Where(e => e.RoutingToken == routing && e.ExpiresAtUtc > now)
            .OrderBy(e => e.Ordinal)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows.Select(ToRecord).ToList();
    }

    public async ValueTask<int> PurgeMailboxAsync(
        RelayDeviceAccountId account,
        CancellationToken ct = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var routing = ToAccountKey(account);
        return await db.RelayQueuedEnvelopes
            .Where(e => e.RoutingToken == routing)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);
    }

    public async ValueTask<int> PruneExpiredEnvelopesAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default)
    {
        var totalPurged = 0;
        while (!ct.IsCancellationRequested)
        {
            await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var stale = await db.RelayQueuedEnvelopes
                .Where(e => e.ExpiresAtUtc <= cutoffUtc)
                .OrderBy(e => e.ExpiresAtUtc)
                .Select(e => e.QueueId)
                .Take(500)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            if (stale.Count == 0)
            {
                break;
            }

            totalPurged += await db.RelayQueuedEnvelopes
                .Where(e => stale.Contains(e.QueueId))
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);

            if (stale.Count < 500)
            {
                break;
            }
        }

        return totalPurged;
    }

    public async ValueTask<bool> AcknowledgeEnvelopeAsync(
        RelayDeviceAccountId account,
        MailboxQueueId queueId,
        CancellationToken ct = default)
    {
        await using var db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var routing = ToAccountKey(account);
        var removed = await db.RelayQueuedEnvelopes
            .Where(e => e.QueueId == queueId.Value && e.RoutingToken == routing)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);
        return removed > 0;
    }

    private static async Task AppendAuthorizedTokenAsync(
        PercolatorRelayDbContext db,
        byte[] routing,
        byte[] uakDigest,
        CancellationToken ct)
    {
        var authorizedTokens = await db.RelayMailboxAuthorizedTokens
            .Where(t => t.RoutingToken == routing)
            .OrderBy(t => t.Ordinal)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var overflow = authorizedTokens.Count - (AuthorizedTokenRingCapacity - 1);
        if (overflow > 0)
        {
            db.RelayMailboxAuthorizedTokens.RemoveRange(authorizedTokens.Take(overflow));
        }

        // Atomic ring-append: the ordinal is computed inside the INSERT statement so
        // concurrent writers on other relay instances can't both claim the same slot.
        // A 23505 means a racer landed between our read and insert — retry re-reads the
        // max under a fresh snapshot (bounded; ring cap is 10).
        const int maxAttempts = 8;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO relay_mailbox_authorized_tokens (routing_token, ordinal, delivery_token)
                    SELECT {routing}, COALESCE(MAX(ordinal), -1) + 1, {uakDigest}
                    FROM relay_mailbox_authorized_tokens
                    WHERE routing_token = {routing}
                    """).ConfigureAwait(false);
                return;
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && attempt < maxAttempts)
            {
            }
        }
    }

    private static async Task<bool> VerifyUakAgainstCapabilityAsync(
        PercolatorRelayDbContext db,
        RelayMailboxCapabilityEntity capability,
        DeliveryToken deliveryToken,
        CancellationToken ct)
    {
        var presentedDigest = SHA256.HashData(deliveryToken.Span);
        if (StoredTokenMatches(capability.DeliveryToken, deliveryToken, presentedDigest))
        {
            return true;
        }

        var authorized = await db.RelayMailboxAuthorizedTokens
            .AsNoTracking()
            .Where(t => t.RoutingToken == capability.RoutingToken)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (var token in authorized)
        {
            if (StoredTokenMatches(token.DeliveryToken, deliveryToken, presentedDigest))
            {
                return true;
            }
        }

        return false;
    }

    // New rows store SHA-256(presented); rows written before digest-at-rest may still
    // hold the raw token — accept either so existing deployments keep working until rotation.
    private static bool StoredTokenMatches(byte[] stored, DeliveryToken presented, byte[] presentedDigest)
    {
        if (stored.Length == 0)
        {
            return false;
        }

        if (stored.Length == presentedDigest.Length &&
            CryptographicOperations.FixedTimeEquals(stored, presentedDigest))
        {
            return true;
        }

        return stored.Length == presented.Length &&
            CryptographicOperations.FixedTimeEquals(stored, presented.Span);
    }

    private static MismatchedDeviceSet? ComputeMismatch(
        PublicIdentityId targetIdentityId,
        IReadOnlyList<RelayMailboxCapabilityEntity> registered,
        IReadOnlyDictionary<DeviceId, RegistrationId> expectedDevices)
    {
        var registeredByDevice = registered.ToDictionary(c => new DeviceId(c.DeviceId), c => c.RegistrationId);
        var missing = new List<DeviceId>();
        var extra = new List<DeviceId>();
        var stale = new List<DeviceId>();

        foreach (var (regDevice, regId) in registeredByDevice)
        {
            if (!expectedDevices.TryGetValue(regDevice, out var expectedRegId))
            {
                missing.Add(regDevice);
            }
            else if (expectedRegId.Value != regId)
            {
                stale.Add(regDevice);
            }
        }

        foreach (var expectedDevice in expectedDevices.Keys)
        {
            if (!registeredByDevice.ContainsKey(expectedDevice))
            {
                extra.Add(expectedDevice);
            }
        }

        if (missing.Count == 0 && extra.Count == 0 && stale.Count == 0)
        {
            return null;
        }

        return new MismatchedDeviceSet(targetIdentityId, missing, extra, stale);
    }

    private static async Task<long> GetActiveQueuedBytesAsync(
        PercolatorRelayDbContext db,
        byte[] routing,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var lengths = await db.RelayQueuedEnvelopes
            .AsNoTracking()
            .Where(e => e.RoutingToken == routing && e.ExpiresAtUtc > now)
            .Select(e => e.EnvelopePayload.Length)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return lengths.Sum(len => (long)len);
    }

    private static RelayQueuedEnvelopeRecord ToRecord(RelayQueuedEnvelopeEntity entity) => new(
        MailboxQueueId.Parse(entity.QueueId),
        entity.EnvelopePayload,
        entity.EnqueuedAtUtc,
        entity.EnvelopeType == 0u ? 1u : entity.EnvelopeType);
}
