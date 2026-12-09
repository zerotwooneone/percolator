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

    /// <summary>
    /// Verifies a server-issued <c>GroupSendEndorsementsResponse</c> against the exact member ACI
    /// set (including self, order-independent) and extracts one serialized
    /// <c>GroupSendEndorsement</c> per member, in the same order as <paramref name="memberIds"/>.
    /// </summary>
    DomainResult<IReadOnlyList<GroupSendEndorsementBytes>> ReceiveGroupSendEndorsements(
        GroupSendEndorsementsResponseBytes response,
        IReadOnlyList<PublicIdentityId> memberIds,
        DateTimeOffset utcNow,
        GroupMasterKey groupMasterKey,
        ServerPublicParamsBytes serverPublicParams);

    /// <summary>
    /// Combines multiple individual <c>GroupSendEndorsement</c>s into one multi-recipient
    /// endorsement (order-independent set operation).
    /// </summary>
    DomainResult<GroupSendEndorsementBytes> CombineGroupSendEndorsements(
        IReadOnlyList<GroupSendEndorsementBytes> endorsements);

    /// <summary>
    /// Removes one member's endorsement from a combined endorsement (used when a member leaves
    /// the group before token expiry).
    /// </summary>
    DomainResult<GroupSendEndorsementBytes> RemoveGroupSendEndorsement(
        GroupSendEndorsementBytes combined,
        GroupSendEndorsementBytes toRemove);

    /// <summary>
    /// Converts an individual or combined <c>GroupSendEndorsement</c> into a serialized
    /// <c>GroupSendFullToken</c> presentable on multi-recipient dispatch or anonymous
    /// group-member pre-key fetch.
    /// </summary>
    DomainResult<GroupSendFullTokenBytes> CreateGroupSendFullToken(
        GroupSendEndorsementBytes endorsement,
        GroupMasterKey groupMasterKey,
        ulong expirationEpochSeconds);

    /// <summary>
    /// Extracts the expiration epoch seconds from a serialized <c>GroupSendEndorsementsResponse</c>.
    /// </summary>
    DomainResult<ulong> GetGroupSendEndorsementsExpiration(GroupSendEndorsementsResponseBytes response);
}
