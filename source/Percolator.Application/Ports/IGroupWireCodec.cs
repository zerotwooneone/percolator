using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Application.Ports;

/// <summary>
/// Relay bookkeeping document echoed inside a signed group change: mutation kind,
/// base/new revisions, actor ciphertext, and optional target/role delta.
/// </summary>
public sealed record GroupChangeActionsDocument(
    GroupLedgerMutationKind MutationKind,
    EpochNumber BaseRevision,
    EpochNumber NewRevision,
    UuidCiphertextBytes ActorCiphertext,
    UuidCiphertextBytes? TargetCiphertext = null,
    ChannelRole? NewRole = null);

/// <summary>
/// Driven port for the Group V2 wire formats (session-flow §7.5). The application layer owns
/// WHAT is encoded, while the infrastructure adapter owns HOW it is encoded (per-field AEAD
/// with epoch-independent slot-bound AAD, padding, and protobuf serialization).
/// </summary>
public interface IGroupWireCodec
{
    EncryptedFieldBytes EncryptTitle(string title, BlobKey blobKey, ChannelId channelId);
    DomainResult<string> DecryptTitle(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId);

    EncryptedFieldBytes EncryptDisappearingTimer(uint? timerSeconds, BlobKey blobKey, ChannelId channelId);
    DomainResult<uint?> DecryptDisappearingTimer(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId);

    EncryptedFieldBytes EncryptMemberProfile(
        GroupMemberProfileCredential credential,
        BlobKey blobKey,
        ChannelId channelId,
        UuidCiphertextBytes memberCiphertext);

    DomainResult<GroupMemberProfileCredential> DecryptMemberProfile(
        EncryptedFieldBytes ciphertext,
        BlobKey blobKey,
        ChannelId channelId,
        UuidCiphertextBytes memberCiphertext);

    GroupChangeActionsBytes SerializeChangeActions(RelayAppliedMutation applied);
    DomainResult<GroupChangeActionsDocument> DeserializeChangeActions(GroupChangeActionsBytes actions);
    DomainResult<GroupChangeActionsDocument> DeserializeSignedChangeActions(SignedGroupChangeBytes signedChange);

    DomainResult<GroupChangeActionsDocument> VerifyAndDeserializeSignedChangeActions(
        SignedGroupChangeBytes signedChange,
        ChannelId channelId,
        IdentityKey relaySigningPublicKey,
        ICryptoEngine cryptoEngine);
}
