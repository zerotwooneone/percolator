using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Persistence;
using Percolator.Infrastructure.Persistence.Entities;
using Percolator.Infrastructure.Protos;
using Percolator.Simulator.Features.Nodes;
using Percolator.Simulator.Features.Topology;

namespace Percolator.Simulator.Features.RelayedChat;

internal sealed class SimulatorNotifyingRelayCapabilityStoreDecorator : IRelayMailboxCapabilityStore, IRelayQueueChaosController
{
    private readonly SimulatedNodeId _nodeId;
    private readonly IRelayMailboxCapabilityStore _inner;
    private readonly IDbContextFactory<PercolatorDbContext> _contextFactory;
    private readonly Action<ExchangeDomainEvent>? _onEvent;

    public SimulatorNotifyingRelayCapabilityStoreDecorator(
        SimulatedNodeId nodeId,
        IRelayMailboxCapabilityStore inner,
        IDbContextFactory<PercolatorDbContext> contextFactory,
        Action<ExchangeDomainEvent>? onEvent = null)
    {
        _nodeId = nodeId;
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _onEvent = onEvent;
    }

    public int TotalEnvelopeCount
    {
        get
        {
            using var db = _contextFactory.CreateDbContext();
            return db.RelayQueuedEnvelopes.Count();
        }
    }

    public IReadOnlyList<QueuedSealedEnvelopeProto> GetHeldEnvelopes()
    {
        using var db = _contextFactory.CreateDbContext();
        return db.RelayQueuedEnvelopes
            .AsNoTracking()
            .OrderBy(e => e.Ordinal)
            .ToList()
            .Select(ToProto)
            .ToList();
    }

    public async ValueTask RegisterAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        DrainToken drainToken,
        CancellationToken ct = default)
    {
        await _inner.RegisterAsync(account, deliveryToken, drainToken, ct).ConfigureAwait(false);
        _onEvent?.Invoke(new ExchangeMailboxRegisteredEvent(
            new PublicIdentityId(_nodeId.Value),
            FormatAccount(account),
            DateTimeOffset.UtcNow));
    }

    public async ValueTask<DomainResult> RegisterVerifiedAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        DrainToken drainToken,
        DrainToken? existingDrainToken = null,
        CancellationToken ct = default)
    {
        var result = await _inner.RegisterVerifiedAsync(
            account, deliveryToken, drainToken, existingDrainToken, ct).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            _onEvent?.Invoke(new ExchangeMailboxRegisteredEvent(
                new PublicIdentityId(_nodeId.Value),
                FormatAccount(account),
                DateTimeOffset.UtcNow));
        }

        return result;
    }

    public async ValueTask<DomainResult> RegisterDeviceAsync(
        RelayDeviceAccountId account,
        RegistrationId registrationId,
        DeliveryToken accountUak,
        DrainToken drainToken,
        DrainToken? existingDrainToken = null,
        CancellationToken ct = default)
    {
        var result = await _inner.RegisterDeviceAsync(
            account, registrationId, accountUak, drainToken, existingDrainToken, ct).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            _onEvent?.Invoke(new ExchangeMailboxRegisteredEvent(
                new PublicIdentityId(_nodeId.Value),
                FormatAccount(account),
                DateTimeOffset.UtcNow));
        }

        return result;
    }

    public async ValueTask<DomainResult> LinkDeviceAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId newDeviceId,
        RegistrationId newRegistrationId,
        DrainToken newDrainToken,
        CancellationToken ct = default)
    {
        var result = await _inner.LinkDeviceAsync(
            ownerIdentityId, newDeviceId, newRegistrationId, newDrainToken, ct).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            _onEvent?.Invoke(new ExchangeMailboxRegisteredEvent(
                new PublicIdentityId(_nodeId.Value),
                FormatAccount(new RelayDeviceAccountId(ownerIdentityId, newDeviceId)),
                DateTimeOffset.UtcNow));
        }

        return result;
    }

    public ValueTask<DomainResult> UnlinkDeviceAsync(
        RelayDeviceAccountId account,
        CancellationToken ct = default)
    {
        return _inner.UnlinkDeviceAsync(account, ct);
    }

    public ValueTask<IReadOnlyList<(DeviceId DeviceId, RegistrationId RegistrationId)>> ListDevicesAsync(
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default)
    {
        return _inner.ListDevicesAsync(ownerIdentityId, ct);
    }

    public ValueTask DeleteAccountAsync(
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default)
    {
        return _inner.DeleteAccountAsync(ownerIdentityId, ct);
    }

    public ValueTask<bool> VerifyDeliveryTokenAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        CancellationToken ct = default)
    {
        return _inner.VerifyDeliveryTokenAsync(account, deliveryToken, ct);
    }

    public ValueTask<bool> VerifyDrainTokenAsync(
        RelayDeviceAccountId account,
        DrainToken drainToken,
        CancellationToken ct = default)
    {
        return _inner.VerifyDrainTokenAsync(account, drainToken, ct);
    }

    public ValueTask<DrainToken?> GetDrainTokenAsync(
        RelayDeviceAccountId account,
        CancellationToken ct = default)
    {
        return _inner.GetDrainTokenAsync(account, ct);
    }

    public async ValueTask EnqueueEnvelopeAsync(
        RelayDeviceAccountId account,
        RelayQueuedEnvelopeRecord envelope,
        CancellationToken ct = default)
    {
        await _inner.EnqueueEnvelopeAsync(account, envelope, ct).ConfigureAwait(false);
        _onEvent?.Invoke(new ExchangeEnvelopeEnqueuedEvent(
            new PublicIdentityId(_nodeId.Value),
            FormatAccount(account),
            envelope.EnvelopePayload.Length,
            DateTimeOffset.UtcNow));
    }

    public async ValueTask<DomainResult> EnqueueEnvelopeAsync(
        RelayDeviceAccountId account,
        DeliveryToken deliveryToken,
        MailboxEnvelope envelope,
        long maxMailboxBytes,
        CancellationToken ct = default)
    {
        var result = await _inner.EnqueueEnvelopeAsync(account, deliveryToken, envelope, maxMailboxBytes, ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            _onEvent?.Invoke(new ExchangeEnvelopeEnqueuedEvent(
                new PublicIdentityId(_nodeId.Value),
                FormatAccount(account),
                envelope.Ciphertext.Length,
                DateTimeOffset.UtcNow));
        }
        return result;
    }

    public async ValueTask<DomainResult<MismatchedDeviceSet?>> EnqueueAuthenticatedInitialAsync(
        RelayDeviceAccountId account,
        RegistrationId expectedRegistrationId,
        MailboxEnvelope envelope,
        uint envelopeType,
        long maxMailboxBytes,
        CancellationToken ct = default)
    {
        var result = await _inner.EnqueueAuthenticatedInitialAsync(
            account, expectedRegistrationId, envelope, envelopeType, maxMailboxBytes, ct).ConfigureAwait(false);
        if (result.IsSuccess && result.Value == null)
        {
            _onEvent?.Invoke(new ExchangeEnvelopeEnqueuedEvent(
                new PublicIdentityId(_nodeId.Value),
                FormatAccount(account),
                envelope.Ciphertext.Length,
                DateTimeOffset.UtcNow));
        }
        return result;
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
        var result = await _inner.EnqueueMultiDeviceAsync(
            targetIdentityId, presentedUak, authorizedByGroupToken, deviceEnvelopes, envelopeType, maxMailboxBytes, ephemeral, ct).ConfigureAwait(false);
        if (result.IsSuccess && result.Value == null && _onEvent != null)
        {
            foreach (var (devId, entry) in deviceEnvelopes)
            {
                _onEvent.Invoke(new ExchangeEnvelopeEnqueuedEvent(
                    new PublicIdentityId(_nodeId.Value),
                    FormatAccount(new RelayDeviceAccountId(targetIdentityId, devId)),
                    entry.Envelope.Ciphertext.Length,
                    DateTimeOffset.UtcNow));
            }
        }
        return result;
    }

    public async ValueTask<DomainResult<MultiRecipientEnqueueOutcome>> EnqueueMultiRecipientAsync(
        IReadOnlyList<MultiRecipientMailboxItem> recipients,
        long maxMailboxBytes,
        bool ephemeral,
        CancellationToken ct = default)
    {
        var result = await _inner.EnqueueMultiRecipientAsync(recipients, maxMailboxBytes, ephemeral, ct).ConfigureAwait(false);
        if (result.IsSuccess && result.Value!.MismatchedRecipients.Count == 0 && _onEvent != null)
        {
            var unreg = new HashSet<PublicIdentityId>(result.Value.UnregisteredRecipientIds);
            foreach (var item in recipients)
            {
                if (unreg.Contains(item.RecipientId))
                {
                    continue;
                }

                foreach (var devId in item.ExpectedDevices.Keys)
                {
                    _onEvent.Invoke(new ExchangeEnvelopeEnqueuedEvent(
                        new PublicIdentityId(_nodeId.Value),
                        FormatAccount(new RelayDeviceAccountId(item.RecipientId, devId)),
                        item.ReceivedMessageBytes.Length,
                        DateTimeOffset.UtcNow));
                }
            }
        }
        return result;
    }

    public ValueTask<IReadOnlyList<RelayQueuedEnvelopeRecord>> GetEnvelopesAsync(
        RelayDeviceAccountId account,
        CancellationToken ct = default)
    {
        return _inner.GetEnvelopesAsync(account, ct);
    }

    public async ValueTask<int> PurgeMailboxAsync(
        RelayDeviceAccountId account,
        CancellationToken ct = default)
    {
        var purged = await _inner.PurgeMailboxAsync(account, ct).ConfigureAwait(false);
        if (purged > 0)
        {
            _onEvent?.Invoke(new ExchangeEnvelopeDrainedEvent(
                new PublicIdentityId(_nodeId.Value),
                FormatAccount(account),
                DateTimeOffset.UtcNow));
        }
        return purged;
    }

    public IDisposable SubscribeMailbox(
        RelayDeviceAccountId account,
        ChannelWriter<RelayQueuedEnvelopeRecord> writer)
    {
        return _inner.SubscribeMailbox(account, writer);
    }

    public async ValueTask<bool> AcknowledgeEnvelopeAsync(
        RelayDeviceAccountId account,
        MailboxQueueId queueId,
        CancellationToken ct = default)
    {
        bool acknowledged = await _inner.AcknowledgeEnvelopeAsync(account, queueId, ct).ConfigureAwait(false);
        if (acknowledged)
        {
            _onEvent?.Invoke(new ExchangeEnvelopeDrainedEvent(
                new PublicIdentityId(_nodeId.Value),
                FormatAccount(account),
                DateTimeOffset.UtcNow));
        }
        return acknowledged;
    }

    public bool DuplicateEnvelope(string? queueId = null)
    {
        using var db = _contextFactory.CreateDbContext();
        var query = db.RelayQueuedEnvelopes.OrderBy(e => e.Ordinal).AsQueryable();
        var target = queueId == null
            ? query.FirstOrDefault()
            : query.FirstOrDefault(e => e.QueueId == queueId);

        if (target == null)
        {
            return false;
        }

        var maxOrdinal = db.RelayQueuedEnvelopes
            .Where(e => e.OwnerIdentityId == target.OwnerIdentityId && e.DeviceId == target.DeviceId)
            .Select(e => (long?)e.Ordinal)
            .Max() ?? -1;

        db.RelayQueuedEnvelopes.Add(new RelayQueuedEnvelopeEntity
        {
            QueueId = $"{target.QueueId}-dup",
            OwnerIdentityId = target.OwnerIdentityId,
            DeviceId = target.DeviceId,
            Ordinal = maxOrdinal + 1,
            EnvelopeType = target.EnvelopeType,
            EnvelopePayload = target.EnvelopePayload,
            EnqueuedAtUtc = target.EnqueuedAtUtc,
            ExpiresAtUtc = target.ExpiresAtUtc
        });
        db.SaveChanges();
        return true;
    }

    public bool FlipBit(string? queueId = null, int byteOffset = 0)
    {
        using var db = _contextFactory.CreateDbContext();
        var query = db.RelayQueuedEnvelopes.OrderBy(e => e.Ordinal).AsQueryable();
        var target = queueId == null
            ? query.FirstOrDefault()
            : query.FirstOrDefault(e => e.QueueId == queueId);

        if (target == null || target.EnvelopePayload.Length == 0)
        {
            return false;
        }

        var payloadBytes = target.EnvelopePayload.ToArray();
        try
        {
            var proto = SealedEnvelopeProto.Parser.ParseFrom(payloadBytes);
            if (!proto.EncryptedPackage.IsEmpty)
            {
                var pkg = proto.EncryptedPackage.ToByteArray();
                var offset = Math.Clamp(byteOffset, 0, pkg.Length - 1);
                pkg[offset] ^= 0x01;
                proto.EncryptedPackage = ByteString.CopyFrom(pkg);
                payloadBytes = proto.ToByteArray();
            }
            else
            {
                payloadBytes[0] ^= 0x01;
            }
        }
        catch (InvalidProtocolBufferException)
        {
            var offset = Math.Clamp(byteOffset, 0, payloadBytes.Length - 1);
            payloadBytes[offset] ^= 0x01;
        }

        target.EnvelopePayload = payloadBytes;
        db.SaveChanges();
        return true;
    }

    public bool ShuffleQueue()
    {
        using var db = _contextFactory.CreateDbContext();
        var accounts = db.RelayQueuedEnvelopes
            .Select(e => new { e.OwnerIdentityId, e.DeviceId })
            .Distinct()
            .ToList();

        bool shuffledAny = false;
        foreach (var acct in accounts)
        {
            var rows = db.RelayQueuedEnvelopes
                .Where(e => e.OwnerIdentityId == acct.OwnerIdentityId && e.DeviceId == acct.DeviceId)
                .OrderBy(e => e.Ordinal)
                .ToList();

            if (rows.Count <= 1)
            {
                continue;
            }

            var originalOrdinals = rows.Select(r => r.Ordinal).ToArray();
            var permuted = originalOrdinals.ToArray();
            for (int i = permuted.Length - 1; i > 0; i--)
            {
                int j = Random.Shared.Next(i + 1);
                (permuted[i], permuted[j]) = (permuted[j], permuted[i]);
            }

            // Two-phase update: stage unique sentinel ordinals before assigning the
            // permutation so intermediate values cannot collide on the unique index.
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].Ordinal = -(i + 1);
            }
            db.SaveChanges();

            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].Ordinal = permuted[i];
            }
            db.SaveChanges();
            shuffledAny = true;
        }

        return shuffledAny;
    }

    private static string FormatAccount(RelayDeviceAccountId account) =>
        $"{account.OwnerIdentityId.Value:N}:{account.DeviceId.Value}";

    private static QueuedSealedEnvelopeProto ToProto(RelayQueuedEnvelopeEntity entity) => new()
    {
        QueueId = entity.QueueId,
        EnvelopePayload = ByteString.CopyFrom(entity.EnvelopePayload),
        EnqueuedAtUtc = Timestamp.FromDateTimeOffset(entity.EnqueuedAtUtc),
        EnvelopeType = entity.EnvelopeType
    };
}
