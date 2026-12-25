using Percolator.Domain.Channels.Events;
using System.ComponentModel;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Channels.Model;

public sealed class DirectChannel : AggregateRoot<ChannelId>
{
    public const int MaxRetainedPayloads = 1000;

    public override ChannelId Id { get; }
    public PublicIdentityId OwnerIdentityId { get; }
    public PublicIdentityId RemotePeerId { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset LastActivityUtc { get; private set; }
    public DirectChannelStatus Status { get; private set; }
    public RelayEndpoint? RelayEndpoint { get; private set; }

    /// <summary>
    /// Canonical relay identity (derived from the relay's pinned signing key) that scopes this
    /// channel's <see cref="ChannelId.DeterministicForDirect"/> preimage. <see cref="RelayEndpoint"/>
    /// remains a network dial hint only and is never used for equality, lookup, or storage keys.
    /// </summary>
    public PublicIdentityId? RelayIdentityId { get; private set; }

    /// <summary>
    /// Channel-level disappearing message timer in seconds; <c>null</c> means disabled.
    /// Countdown starts at message receipt and is never retroactively applied to older messages.
    /// </summary>
    public uint? DisappearingMessageTimerSeconds { get; private set; }

    private readonly List<ChannelPayload> _payloads = [];
    private readonly HashSet<PayloadId> _payloadIds = [];
    public IReadOnlyList<ChannelPayload> Payloads => _payloads.AsReadOnly();

    private DirectChannel(
        ChannelId id,
        PublicIdentityId ownerIdentityId,
        PublicIdentityId remotePeerId,
        DateTimeOffset createdAtUtc,
        DirectChannelStatus status = DirectChannelStatus.Active,
        RelayEndpoint? relayEndpoint = null,
        PublicIdentityId? relayIdentityId = null)
    {
        Id = id;
        OwnerIdentityId = ownerIdentityId;
        RemotePeerId = remotePeerId;
        CreatedAtUtc = createdAtUtc;
        LastActivityUtc = createdAtUtc;
        Status = status;
        RelayEndpoint = relayEndpoint;
        RelayIdentityId = relayIdentityId;
    }

    public static DomainResult<DirectChannel> Create(
        ChannelId id,
        PublicIdentityId ownerIdentityId,
        PublicIdentityId remotePeerId,
        IDateTimeProvider timeProvider,
        DirectChannelStatus status = DirectChannelStatus.Active,
        RelayEndpoint? relayEndpoint = null,
        PublicIdentityId? relayIdentityId = null)
    {
        if (!id.IsValid)
        {
            return DomainResult<DirectChannel>.Failure(new DomainError("INVALID_CHANNEL_ID", "ChannelId cannot be empty."));
        }

        if (!ownerIdentityId.IsValid)
        {
            return DomainResult<DirectChannel>.Failure(new DomainError("INVALID_OWNER_ID", "OwnerIdentityId cannot be empty."));
        }

        if (!remotePeerId.IsValid)
        {
            return DomainResult<DirectChannel>.Failure(new DomainError("INVALID_PEER_ID", "RemotePeerId cannot be empty."));
        }

        if (ownerIdentityId == remotePeerId)
        {
            return DomainResult<DirectChannel>.Failure(new DomainError("SELF_CHANNEL_NOT_ALLOWED", "Owner cannot establish a direct channel with self."));
        }

        if (!Enum.IsDefined(status))
        {
            return DomainResult<DirectChannel>.Failure(new DomainError("INVALID_CHANNEL_STATUS", $"Invalid direct channel status: {status}."));
        }

        var channel = new DirectChannel(id, ownerIdentityId, remotePeerId, timeProvider.UtcNow, status, relayEndpoint, relayIdentityId);
        channel.AddDomainEvent(new DirectChannelCreatedDomainEvent(id, ownerIdentityId, remotePeerId, status, relayEndpoint, timeProvider.UtcNow));
        return DomainResult<DirectChannel>.Success(channel);
    }

    public DomainResult UpdateRelayEndpoint(RelayEndpoint relayEndpoint, IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (relayEndpoint is null)
        {
            return DomainResult.Failure(new DomainError("MISSING_RELAY_ENDPOINT", "RelayEndpoint cannot be null."));
        }

        RelayEndpoint = relayEndpoint;
        LastActivityUtc = timeProvider.UtcNow;
        return DomainResult.Success();
    }

    public DomainResult Activate(IDateTimeProvider timeProvider, RelayEndpoint? relayEndpoint = null, PublicIdentityId? relayIdentityId = null)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (relayEndpoint != null)
        {
            RelayEndpoint = relayEndpoint;
        }

        if (relayIdentityId.HasValue)
        {
            RelayIdentityId = relayIdentityId;
        }

        if (RelayEndpoint is null)
        {
            return DomainResult.Failure(new DomainError("MISSING_RELAY_ENDPOINT", "DirectChannel cannot be activated without a RelayEndpoint."));
        }

        if (Status == DirectChannelStatus.Active)
        {
            return DomainResult.Success();
        }

        Status = DirectChannelStatus.Active;
        LastActivityUtc = timeProvider.UtcNow;
        AddDomainEvent(new DirectChannelActivatedDomainEvent(
            Id,
            OwnerIdentityId,
            RemotePeerId,
            RelayEndpoint,
            timeProvider.UtcNow));

        return DomainResult.Success();
    }

    /// <summary>
    /// Sets (or disables) the channel-level disappearing message timer. Last-write-wins ordering
    /// for racing 1:1 timer updates is enforced by the application layer comparing wire
    /// <c>TimestampUnixMs</c> values before invoking this method.
    /// </summary>
    public DomainResult SetDisappearingMessageTimer(uint? seconds)
    {
        if (!DisappearingMessageTimerRules.TryNormalize(seconds, out var normalized))
        {
            return DomainResult.Failure(new DomainError(
                "INVALID_DISAPPEARING_TIMER",
                $"Disappearing message timer must be null, 0, or in range 1..{DisappearingMessageTimerRules.MaxTimerSeconds} seconds."));
        }

        DisappearingMessageTimerSeconds = normalized;
        return DomainResult.Success();
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static DirectChannel Rehydrate(
        ChannelId id,
        PublicIdentityId ownerIdentityId,
        PublicIdentityId remotePeerId,
        DateTimeOffset createdAtUtc,
        DateTimeOffset lastActivityUtc,
        IEnumerable<ChannelPayload>? payloads = null,
        DirectChannelStatus status = DirectChannelStatus.Active,
        RelayEndpoint? relayEndpoint = null,
        uint? disappearingMessageTimerSeconds = null,
        PublicIdentityId? relayIdentityId = null)
    {
        if (!id.IsValid) throw new ArgumentException("ChannelId cannot be empty.", nameof(id));
        if (!ownerIdentityId.IsValid) throw new ArgumentException("OwnerIdentityId cannot be empty.", nameof(ownerIdentityId));
        if (!remotePeerId.IsValid) throw new ArgumentException("RemotePeerId cannot be empty.", nameof(remotePeerId));
        if (ownerIdentityId == remotePeerId) throw new ArgumentException("Owner cannot establish a direct channel with self.", nameof(remotePeerId));
        if (!Enum.IsDefined(status)) throw new ArgumentOutOfRangeException(nameof(status), status, "Invalid direct channel status.");
        if (!DisappearingMessageTimerRules.TryNormalize(disappearingMessageTimerSeconds, out var normalizedTimer)) throw new ArgumentOutOfRangeException(nameof(disappearingMessageTimerSeconds), disappearingMessageTimerSeconds, "Invalid disappearing message timer.");

        var channel = new DirectChannel(id, ownerIdentityId, remotePeerId, createdAtUtc, status, relayEndpoint, relayIdentityId)
        {
            LastActivityUtc = lastActivityUtc,
            DisappearingMessageTimerSeconds = normalizedTimer
        };
        if (payloads != null)
        {
            foreach (var payload in payloads)
            {
                ArgumentNullException.ThrowIfNull(payload);
                if (!channel._payloadIds.Add(payload.Id))
                {
                    throw new ArgumentException($"Duplicate payload with ID {payload.Id} cannot be rehydrated.", nameof(payloads));
                }
                channel._payloads.Add(payload);
            }

            if (channel._payloads.Count > MaxRetainedPayloads)
            {
                throw new ArgumentException($"DirectChannel cannot retain more than {MaxRetainedPayloads} payloads.", nameof(payloads));
            }
        }
        return channel;
    }

    public DomainResult AppendPayload(ChannelPayload payload, IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (!payload.Id.IsValid)
        {
            return DomainResult.Failure(new DomainError("INVALID_PAYLOAD_ID", "Payload identifier cannot be empty."));
        }

        if (payload.ChannelId != Id)
        {
            return DomainResult.Failure(new DomainError("CHANNEL_MISMATCH", "Payload does not belong to this channel."));
        }

        if (payload.AuthorId != OwnerIdentityId && payload.AuthorId != RemotePeerId)
        {
            return DomainResult.Failure(new DomainError("SENDER_NOT_PARTICIPANT", "Payload author is not a participant in this direct channel."));
        }

        if (!_payloadIds.Add(payload.Id))
        {
            return DomainResult.Failure(new DomainError("DUPLICATE_PAYLOAD_ID", "A payload with this identifier has already been appended to the channel."));
        }

        while (_payloads.Count >= MaxRetainedPayloads)
        {
            var oldest = _payloads[0];
            _payloads.RemoveAt(0);
            _payloadIds.Remove(oldest.Id);
        }

        _payloads.Add(payload);
        LastActivityUtc = timeProvider.UtcNow;

        AddDomainEvent(new PayloadAppendedEvent(Id, payload.Id, LastActivityUtc));

        return DomainResult.Success();
    }
}
