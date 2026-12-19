using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Ports;

/// <summary>
/// Strongly-typed membership projection status carried inside the encrypted roster document.
/// Mirrors the wire encoding one-to-one but is owned by the application layer so no
/// wire-format enum leaks onto the port surface.
/// </summary>
public enum RosterMembershipStatus
{
    Unknown = 0,
    Active = 1,
    Invited = 2,
    Declined = 3,
    Expired = 4
}

/// <summary>
/// Application-level projection of one roster entry as recovered from (or written into)
/// the encrypted roster document. Wire encryption/serialization details stay behind the port.
/// </summary>
public sealed record RosterEntry(
    PublicIdentityId MemberId,
    ChannelRole Role,
    RosterMembershipStatus MembershipStatus,
    PublicIdentityId? InvitedBy = null,
    GroupMemberProfileCredential? ProfileCredential = null);

/// <summary>
/// Relay bookkeeping document echoed inside a signed group change: mutation kind plus the
/// base revision the mutation was committed against. Never carries member identities or titles.
/// </summary>
public sealed record GroupChangeActionsDocument(
    GroupLedgerMutationKind MutationKind,
    EpochNumber BaseRevision);

/// <summary>
/// Driven port for the Group V2 wire formats (session-flow §7.5). The application layer owns
/// WHAT is encoded — roster projection shape, mutation ordering metadata — while the
/// infrastructure adapter owns HOW it is encoded (protobuf serialization, AES-GCM sealing,
/// nonce/AAD layout). No wire-format types cross this boundary.
/// </summary>
public interface IGroupWireCodec
{
    /// <summary>
    /// Seals the full roster projection of a group for storage on the blind relay.
    /// <paramref name="targetEpoch"/> is the epoch/revision the blob will be stored at
    /// (0 for genesis, base epoch + 1 for mutations) and is cryptographically bound to the blob.
    /// </summary>
    EncryptedEntriesBlob EncryptRoster(
        GroupChannel group,
        BlobKey blobKey,
        EpochNumber targetEpoch);

    /// <summary>
    /// Opens and deserializes a roster blob fetched from the relay. <paramref name="epoch"/> is
    /// the revision the relay reports; a blob sealed for a different epoch must fail.
    /// </summary>
    DomainResult<(string Title, IReadOnlyList<RosterEntry> Entries, uint? DisappearingMessageTimerSeconds)> DecryptRoster(
        EncryptedEntriesBlob blob,
        BlobKey blobKey,
        ChannelId channelId,
        EpochNumber epoch);

    /// <summary>Serializes relay bookkeeping actions for a mutation commit.</summary>
    GroupChangeActionsBytes SerializeChangeActions(
        GroupLedgerMutationKind kind,
        EpochNumber baseRevision);

    /// <summary>Deserializes relay bookkeeping actions.</summary>
    DomainResult<GroupChangeActionsDocument> DeserializeChangeActions(
        GroupChangeActionsBytes actions);

    /// <summary>
    /// Reads the embedded bookkeeping actions out of a relay-signed group change envelope.
    /// Used by recipients fan-out-side to classify mutations without trusting the fan-out sender.
    /// </summary>
    DomainResult<GroupChangeActionsDocument> DeserializeSignedChangeActions(
        SignedGroupChangeBytes signedChange);
}
