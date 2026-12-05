using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

public sealed record CachedAuthCredential(
    ServerPublicParamsBytes ServerPublicParams,
    AuthCredentialBytes Credential,
    ulong RedemptionTimeEpochSeconds);

/// <summary>
/// Driven port for caching received auth credentials by relay endpoint, owner identity,
/// and UTC-midnight redemption time.
/// </summary>
public interface IAuthCredentialStore
{
    Task<CachedAuthCredential?> GetAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        ulong redemptionTimeEpochSeconds,
        CancellationToken ct = default);

    Task SaveAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        CachedAuthCredential credential,
        CancellationToken ct = default);
}
