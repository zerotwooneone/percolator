namespace Percolator.Application.Connections;

using System;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Connections.Events;
using Percolator.Application.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.PluginSdk.Events;

public sealed class PeerVerificationWorkflow : IPeerVerificationWorkflow
{
    private readonly IPeerIdentityKeyPinStore _pinStore;
    private readonly IEventPublisher _eventPublisher;
    private readonly IDateTimeProvider _timeProvider;

    public PeerVerificationWorkflow(
        IPeerIdentityKeyPinStore pinStore,
        IEventPublisher eventPublisher,
        IDateTimeProvider timeProvider)
    {
        _pinStore = pinStore ?? throw new ArgumentNullException(nameof(pinStore));
        _eventPublisher = eventPublisher ?? throw new ArgumentNullException(nameof(eventPublisher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<DomainResult> AcknowledgeKeyChangeAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        IdentityKey expectedKey,
        CancellationToken ct = default)
    {
        var now = _timeProvider.UtcNow;
        var result = await _pinStore.AcknowledgeKeyChangeAsync(ownerId, peerId, expectedKey, now, ct).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result;
        }

        await _eventPublisher.PublishAsync(
            new PeerVerificationChangedEvent(ownerId, peerId, IdentityVerificationStatus.Default, false, now), ct)
            .ConfigureAwait(false);
        return DomainResult.Success();
    }

    public async Task<DomainResult> SetVerificationStatusAsync(
        PublicIdentityId ownerId,
        PublicIdentityId peerId,
        IdentityKey expectedKey,
        IdentityVerificationStatus status,
        CancellationToken ct = default)
    {
        var now = _timeProvider.UtcNow;
        var result = await _pinStore.SetVerificationStatusAsync(ownerId, peerId, expectedKey, status, now, ct).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result;
        }

        var record = await _pinStore.GetPinRecordAsync(ownerId, peerId, ct).ConfigureAwait(false);
        await _eventPublisher.PublishAsync(
            new PeerVerificationChangedEvent(ownerId, peerId, status, record?.NeedsApproval ?? false, now), ct)
            .ConfigureAwait(false);
        return DomainResult.Success();
    }
}
