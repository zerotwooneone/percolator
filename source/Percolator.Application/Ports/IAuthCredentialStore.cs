using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

public sealed record CachedAuthCredential(
    ServerPublicParamsBytes ServerPublicParams,
    AuthCredentialBytes Credential,
    ulong RedemptionTimeEpochSeconds);

/// <summary>
/// Driven port for caching received auth credentials by relay identity, owner identity,
/// and UTC-midnight redemption time. Keyed by the relay's cryptographic identity rather
/// than its mutable <see cref="RelayEndpoint"/> URL — an <c>AuthCredentialWithPni</c> is
/// issued by the relay's <c>ServerSecretParams</c> and stays valid across endpoint edits.
/// </summary>
public interface IAuthCredentialStore
{
    Task<CachedAuthCredential?> GetAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        ulong redemptionTimeEpochSeconds,
        CancellationToken ct = default);

    Task SaveAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        CachedAuthCredential credential,
        CancellationToken ct = default);
}
