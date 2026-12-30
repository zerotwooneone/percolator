using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Ports;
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

    public Task<PendingMailboxRegistration?> GetByApplicantIdentityIdAsync(
        PublicIdentityId applicantIdentityId,
        CancellationToken ct = default)
    {
        return _inner.GetByApplicantIdentityIdAsync(applicantIdentityId, ct);
    }

    public Task<IReadOnlyList<PendingMailboxRegistration>> GetPendingByRelayIdAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        return _inner.GetPendingByRelayIdAsync(relayIdentityId, ct);
    }

    public Task<int> CountPendingByRelayIdAsync(
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        return _inner.CountPendingByRelayIdAsync(relayIdentityId, ct);
    }

    public Task<int> PruneStalePendingRegistrationsAsync(
        PublicIdentityId relayIdentityId,
        DateTimeOffset requestedBeforeUtc,
        CancellationToken ct = default)
    {
        return _inner.PruneStalePendingRegistrationsAsync(relayIdentityId, requestedBeforeUtc, ct);
    }

    public async Task SaveAsync(
        PendingMailboxRegistration registration,
        CancellationToken ct = default)
    {
        await _inner.SaveAsync(registration, ct).ConfigureAwait(false);
        _onEvent?.Invoke(new ExchangeRegistrationModerationChangedEvent(
            registration.RelayIdentityId,
            Convert.ToHexString(registration.ApplicantIdentityId.ToByteArray()),
            DateTimeOffset.UtcNow));
    }

    public async Task UpdateStatusAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId applicantIdentityId,
        RegistrationModerationStatus status,
        CancellationToken ct = default)
    {
        await _inner.UpdateStatusAsync(relayIdentityId, applicantIdentityId, status, ct).ConfigureAwait(false);
        _onEvent?.Invoke(new ExchangeRegistrationModerationChangedEvent(
            relayIdentityId,
            Convert.ToHexString(applicantIdentityId.ToByteArray()),
            DateTimeOffset.UtcNow));
    }

    public Task DeleteByApplicantAsync(
        PublicIdentityId applicantIdentityId,
        CancellationToken ct = default) =>
        _inner.DeleteByApplicantAsync(applicantIdentityId, ct);
}
