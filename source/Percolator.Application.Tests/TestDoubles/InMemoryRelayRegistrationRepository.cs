using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryRelayRegistrationRepository : IRelayRegistrationRepository
{
    private readonly Dictionary<PublicIdentityId, RelayRegistration> _registrations = [];

    public Task<RelayRegistration?> GetByIdAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
    {
        _registrations.TryGetValue(relayIdentityId, out var registration);
        return Task.FromResult(registration);
    }

    public Task<IReadOnlyList<RelayRegistration>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RelayRegistration>>(_registrations.Values.ToList());

    public Task<IReadOnlyList<RelayRegistration>> GetByOwnerIdentityAsync(PublicIdentityId ownerIdentityId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RelayRegistration>>(_registrations.Values
            .Where(r => r.Bindings.Any(b => b.OwnerIdentityId == ownerIdentityId))
            .ToList());

    public Task SaveAsync(RelayRegistration registration, CancellationToken ct = default)
    {
        _registrations[registration.Id] = registration;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(PublicIdentityId relayIdentityId, CancellationToken ct = default)
    {
        _registrations.Remove(relayIdentityId);
        return Task.CompletedTask;
    }
}
