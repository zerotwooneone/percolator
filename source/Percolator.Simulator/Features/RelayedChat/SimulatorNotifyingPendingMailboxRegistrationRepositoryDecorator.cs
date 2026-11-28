using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Simulator.Features.Nodes;

namespace Percolator.Simulator.Features.RelayedChat;

internal sealed class SimulatorNotifyingPendingMailboxRegistrationRepositoryDecorator : IPendingMailboxRegistrationRepository
{
    private readonly IPendingMailboxRegistrationRepository _inner;
    private readonly Action<ExchangeDomainEvent>? _onEvent;

    public SimulatorNotifyingPendingMailboxRegistrationRepositoryDecorator(
        IPendingMailboxRegistrationRepository inner,
        Action<ExchangeDomainEvent>? onEvent = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _onEvent = onEvent;
    }

    public Task<PendingMailboxRegistration?> GetByApplicantRoutingTokenAsync(
        BlindedRoutingToken applicantRoutingToken,
        CancellationToken ct = default)
    {
        return _inner.GetByApplicantRoutingTokenAsync(applicantRoutingToken, ct);
    }

    public Task<IReadOnlyList<PendingMailboxRegistration>> GetPendingByRelayIdAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        return _inner.GetPendingByRelayIdAsync(relayIdentityId, ct);
    }

    public async Task SaveAsync(
        PendingMailboxRegistration registration,
        CancellationToken ct = default)
    {
        await _inner.SaveAsync(registration, ct).ConfigureAwait(false);
        _onEvent?.Invoke(new ExchangeRegistrationModerationChangedEvent(
            registration.RelayIdentityId,
            Convert.ToHexString(registration.ApplicantRoutingToken.ToByteArray()),
            DateTimeOffset.UtcNow));
    }

    public async Task UpdateStatusAsync(
        PublicIdentityId relayIdentityId,
        BlindedRoutingToken applicantRoutingToken,
        RegistrationModerationStatus status,
        CancellationToken ct = default)
    {
        await _inner.UpdateStatusAsync(relayIdentityId, applicantRoutingToken, status, ct).ConfigureAwait(false);
        _onEvent?.Invoke(new ExchangeRegistrationModerationChangedEvent(
            relayIdentityId,
            Convert.ToHexString(applicantRoutingToken.ToByteArray()),
            DateTimeOffset.UtcNow));
    }
}
