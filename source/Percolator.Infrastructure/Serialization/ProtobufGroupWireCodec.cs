using System.Buffers.Binary;
using System.Security.Cryptography;
using Google.Protobuf;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Serialization.GroupWire;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Infrastructure.Serialization;

/// <summary>
/// Protobuf + AES-GCM adapter for the <see cref="IGroupWireCodec"/> driven port.
/// The roster is protobuf-serialized and encrypted with the group blob key; the relay only
/// ever stores the opaque ciphertext. Every encryption uses a fresh cryptographically random
/// 12-byte AES-GCM nonce prepended to the ciphertext: a deterministic nonce (e.g. derived
/// from the epoch) would repeat whenever two members race mutations against the same base
/// epoch, and (key, nonce) reuse in AES-GCM is catastrophic — it exposes plaintext XOR and
/// the GHASH authentication key. The (channel, epoch) pair is bound into the associated data
/// so a malicious relay cannot replay a stale roster blob under a newer revision.
/// </summary>
public sealed class ProtobufGroupWireCodec : IGroupWireCodec
{
    private const int NonceLength = 12;
    private const int AesGcmTagLength = 16;
    // AAD binds the blob to exactly one (channel, epoch) pair: 16-byte ChannelId followed
    // by the 4-byte little-endian epoch.
    private const int AadLength = 20;

    private readonly ICryptoEngine _cryptoEngine;

    public ProtobufGroupWireCodec(ICryptoEngine cryptoEngine)
    {
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
    }

    public EncryptedEntriesBlob EncryptRoster(
        GroupChannel group,
        BlobKey blobKey,
        EpochNumber targetEpoch)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(blobKey);

        // The relay roster only ever contains Active and Invited (pending) members.
        // Declined members are dropped via DeletePending mutations; expiry is local-only
        // and never appears in the relay projection.
        var document = new GroupRosterDocument { Title = group.Name };
        if (group.DisappearingMessageTimerSeconds.HasValue)
        {
            document.DisappearingMessageTimerSeconds = group.DisappearingMessageTimerSeconds.Value;
        }
        foreach (var member in group.Members.Where(m => m.IsActive || m.IsInvited))
        {
            var entry = new GroupRosterEntry
            {
                MemberId = ByteString.CopyFrom(member.Id.ToByteArray()),
                Role = (int)member.Role,
                MembershipStatus = ToWireStatus(member)
            };
            if (member.State is MembershipState.Invited invited)
            {
                entry.InvitedBy = ByteString.CopyFrom(invited.InvitedBy.ToByteArray());
            }
            if (member.IsActive && member.ProfileCredential is { } cred)
            {
                entry.ProfileKey = ByteString.CopyFrom(cred.ProfileKeySpan);
                entry.IdentityPublicKey = ByteString.CopyFrom(cred.IdentityPublicKey.Span);
                entry.ProfileRevision = cred.ProfileRevision;
                entry.CredentialSignature = ByteString.CopyFrom(cred.CredentialSignatureSpan);
            }
            document.Entries.Add(entry);
        }

        var plaintext = document.ToByteArray();

        Span<byte> aad = stackalloc byte[AadLength];
        WriteAad(group.Id, targetEpoch, aad);

        var nonce = new byte[NonceLength];
        RandomNumberGenerator.Fill(nonce);

        var ciphertext = _cryptoEngine.EncryptAesGcm(
            blobKey.Span,
            nonce,
            plaintext,
            aad);

        // Wire format: nonce || ciphertext. The nonce is random per encryption, so it must
        // travel with the blob; it is not secret.
        var blobBytes = new byte[NonceLength + ciphertext.Length];
        nonce.CopyTo(blobBytes, 0);
        ciphertext.CopyTo(blobBytes, NonceLength);
        return EncryptedEntriesBlob.FromSpan(blobBytes);
    }

    public DomainResult<(string Title, IReadOnlyList<RosterEntry> Entries, uint? DisappearingMessageTimerSeconds)> DecryptRoster(
        EncryptedEntriesBlob blob,
        BlobKey blobKey,
        ChannelId channelId,
        EpochNumber epoch)
    {
        ArgumentNullException.ThrowIfNull(blob);
        ArgumentNullException.ThrowIfNull(blobKey);

        try
        {
            Span<byte> aad = stackalloc byte[AadLength];
            WriteAad(channelId, epoch, aad);

            if (blob.Length <= NonceLength + AesGcmTagLength)
            {
                return DomainResult<(string, IReadOnlyList<RosterEntry>, uint?)>.Failure(
                    new DomainError("ROSTER_DECODE_FAILED", "Roster blob is too short to contain a nonce and authentication tag."));
            }

            var plaintext = _cryptoEngine.DecryptAesGcm(
                blobKey.Span,
                blob.Span[..NonceLength],
                blob.Span[NonceLength..],
                aad);
            var document = GroupRosterDocument.Parser.ParseFrom(plaintext);

            var entries = document.Entries
                .Select(e =>
                {
                    var status = FromWireStatus(e.MembershipStatus);
                    GroupMemberProfileCredential? cred = null;
                    if (status == Application.Ports.RosterMembershipStatus.Active &&
                        e.ProfileKey.Length == 32 &&
                        e.IdentityPublicKey.Length == 32 &&
                        e.CredentialSignature.Length == 64)
                    {
                        cred = new GroupMemberProfileCredential(
                            e.ProfileKey.Span,
                            Domain.Identities.ValueObjects.IdentityKey.FromSpan(e.IdentityPublicKey.Span),
                            Math.Max(1u, e.ProfileRevision),
                            e.CredentialSignature.Span);
                    }

                    return new RosterEntry(
                        PublicIdentityId.FromBytes(e.MemberId.Span),
                        (ChannelRole)e.Role,
                        status,
                        e.InvitedBy.Length == 16 ? PublicIdentityId.FromBytes(e.InvitedBy.Span) : null,
                        cred);
                })
                .ToArray();

            uint? timerSeconds = document.HasDisappearingMessageTimerSeconds
                ? document.DisappearingMessageTimerSeconds
                : null;

            return DomainResult<(string, IReadOnlyList<RosterEntry>, uint?)>.Success(
                (document.Title, entries, timerSeconds));
        }
        catch (Exception ex)
        {
            return DomainResult<(string, IReadOnlyList<RosterEntry>, uint?)>.Failure(
                new DomainError("ROSTER_DECODE_FAILED", $"Failed to decrypt or decode roster blob: {ex.Message}"));
        }
    }

    public GroupChangeActionsBytes SerializeChangeActions(
        GroupLedgerMutationKind kind,
        EpochNumber baseRevision)
    {
        var actions = new GroupChangeActions
        {
            MutationKind = (int)kind,
            BaseRevision = baseRevision.Value
        };

        return GroupChangeActionsBytes.FromSpan(actions.ToByteArray());
    }

    public DomainResult<GroupChangeActionsDocument> DeserializeChangeActions(
        GroupChangeActionsBytes actions)
    {
        ArgumentNullException.ThrowIfNull(actions);

        try
        {
            var wire = GroupChangeActions.Parser.ParseFrom(actions.Span);
            return DomainResult<GroupChangeActionsDocument>.Success(
                new GroupChangeActionsDocument(
                    (GroupLedgerMutationKind)wire.MutationKind,
                    new EpochNumber(wire.BaseRevision)));
        }
        catch (Exception ex)
        {
            return DomainResult<GroupChangeActionsDocument>.Failure(
                new DomainError("ACTIONS_DECODE_FAILED", $"Failed to decode group change actions: {ex.Message}"));
        }
    }

    public DomainResult<GroupChangeActionsDocument> DeserializeSignedChangeActions(
        SignedGroupChangeBytes signedChange)
    {
        ArgumentNullException.ThrowIfNull(signedChange);

        try
        {
            var change = GroupChange.Parser.ParseFrom(signedChange.Span);
            return DeserializeChangeActions(GroupChangeActionsBytes.FromSpan(change.Actions.Span));
        }
        catch (Exception ex)
        {
            return DomainResult<GroupChangeActionsDocument>.Failure(
                new DomainError("ACTIONS_DECODE_FAILED", $"Failed to decode signed group change: {ex.Message}"));
        }
    }

    private static void WriteAad(ChannelId channelId, EpochNumber epoch, Span<byte> destination)
    {
        channelId.TryWriteBytes(destination[..16]);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[16..20], epoch.Value);
    }

    private static GroupWire.RosterMembershipStatus ToWireStatus(ChannelMember member)
    {
        return member.State switch
        {
            MembershipState.Active => GroupWire.RosterMembershipStatus.Active,
            MembershipState.Invited => GroupWire.RosterMembershipStatus.Invited,
            MembershipState.Declined => GroupWire.RosterMembershipStatus.Declined,
            MembershipState.Expired => GroupWire.RosterMembershipStatus.Expired,
            _ => GroupWire.RosterMembershipStatus.Unknown
        };
    }

    private static Application.Ports.RosterMembershipStatus FromWireStatus(GroupWire.RosterMembershipStatus wire)
    {
        return wire switch
        {
            GroupWire.RosterMembershipStatus.Active => Application.Ports.RosterMembershipStatus.Active,
            GroupWire.RosterMembershipStatus.Invited => Application.Ports.RosterMembershipStatus.Invited,
            GroupWire.RosterMembershipStatus.Declined => Application.Ports.RosterMembershipStatus.Declined,
            GroupWire.RosterMembershipStatus.Expired => Application.Ports.RosterMembershipStatus.Expired,
            _ => Application.Ports.RosterMembershipStatus.Unknown
        };
    }
}
