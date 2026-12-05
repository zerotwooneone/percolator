using Percolator.Domain.Common;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Security.Ports;

/// <summary>
/// Client-side port for Signal Groups V2 (zkgroup) <c>AuthCredentialWithPni</c> reception
/// and presentation generation.
/// </summary>
public interface IZkProofEngine
{
    /// <summary>
    /// Receives and verifies a server-issued <c>AuthCredentialWithPniResponse</c>, producing the
    /// client-persisted credential. Percolator does not use phone numbers: implementations pass
    /// the ACI bytes for both <c>aciBytes16</c> and <c>pniBytes16</c> (PNI convention).
    /// </summary>
    DomainResult<AuthCredentialBytes> ReceiveAuthCredential(
        AuthCredentialResponseBytes response,
        PublicIdentityId aci,
        ulong redemptionTimeEpochSeconds,
        ServerPublicParamsBytes serverPublicParams);

    /// <summary>
    /// Generates a zero-knowledge <c>AuthCredentialWithPniPresentation</c> proving the presenter
    /// holds a valid credential for the group. The presentation is not bound to any transcript
    /// challenge — it proves membership/identity only.
    /// </summary>
    ZkPresentationBytes PresentAuthCredential(
        AuthCredentialBytes credential,
        ServerPublicParamsBytes serverPublicParams,
        GroupMasterKey groupMasterKey);
}
