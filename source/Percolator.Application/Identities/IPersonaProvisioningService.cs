namespace Percolator.Application.Identities;

using System.Threading;
using System.Threading.Tasks;
using Percolator.Domain.Common;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

public sealed record ProvisionedPersonaIdentity(
    PublicIdentityId IdentityId,
    string DisplayName,
    IdentityKey IdentityPublicKey,
    SignedPreKeyId InitialSignedPreKeyId,
    PqPreKeyId InitialPqSignedPreKeyId);

public interface IPersonaProvisioningService
{
    Task<DomainResult<ProvisionedPersonaIdentity>> ProvisionUserPersonaAsync(
        PublicIdentityId identityId,
        string displayName,
        DeviceId deviceId,
        CancellationToken ct = default);
}
