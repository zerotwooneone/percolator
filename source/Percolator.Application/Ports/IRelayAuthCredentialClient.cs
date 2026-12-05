using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

public sealed record AuthCredentialIssuanceResult(
    ServerPublicParamsBytes ServerPublicParams,
    AuthCredentialResponseBytes Response);

/// <summary>
/// Driven port for requesting a relay-issued Signal Groups V2 auth credential.
/// The application contract intentionally carries no authentication material; Infrastructure
/// binds the request to local identity proof-of-possession and relay mailbox authentication.
/// </summary>
public interface IRelayAuthCredentialClient
{
    Task<DomainResult<AuthCredentialIssuanceResult>> IssueAuthCredentialAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        ulong redemptionTimeEpochSeconds,
        CancellationToken ct = default);
}
