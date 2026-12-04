using System.Buffers.Binary;
using System.Security.Cryptography;
using Google.Protobuf;
using Percolator.Application.Groups.Wire;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Groups;

/// <summary>
/// Client-side codec for the anonymous group roster state blob.
/// The roster is protobuf-serialized and encrypted with the group blob key; the relay only
/// ever stores the opaque ciphertext. All group members share this encoding so any member can
/// decrypt and reconcile local state. Every encryption uses a fresh cryptographically random
/// 12-byte AES-GCM nonce prepended to the ciphertext: a deterministic nonce (e.g. derived from
/// the epoch) would repeat whenever two members race mutations against the same base epoch,
/// and (key, nonce) reuse in AES-GCM is catastrophic — it exposes plaintext XOR and the GHASH
/// authentication key.
/// </summary>
public static class GroupRosterCodec
{
    public sealed record RosterEntry(
        PublicIdentityId MemberId,
        ChannelRole Role,
        RosterMembershipStatus MembershipStatus,
        PublicIdentityId? InvitedBy = null);

    /// <summary>
    /// Serializes and encrypts the full roster projection of a <see cref="GroupChannel"/>.
    /// <paramref name="targetEpoch"/> is the epoch/revision the blob will be stored at on the relay
    /// (0 for genesis, base epoch + 1 for mutations).
    /// </summary>
    public static EncryptedEntriesBlob EncryptRoster(
        GroupChannel group,
        BlobKey blobKey,
        EpochNumber targetEpoch,
        ICryptoEngine cryptoEngine)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(blobKey);
        ArgumentNullException.ThrowIfNull(cryptoEngine);
        // The relay roster only ever contains Active and Invited (pending) members.
        // Declined members are dropped via DeletePending mutations; expiry is local-only
        // and never appears in the relay projection.
        var document = new GroupRosterDocument { Title = group.Name };
        foreach (var member in group.Members.Where(m => m.IsActive || m.IsInvited))
        {
            var entry = new GroupRosterEntry
            {
                MemberId = ByteString.CopyFrom(member.Id.ToByteArray()),
                Role = (int)member.Role,
                MembershipStatus = DescribeStatus(member)
            };
            if (member.State is MembershipState.Invited invited)
            {
                entry.InvitedBy = ByteString.CopyFrom(invited.InvitedBy.ToByteArray());
            }
            document.Entries.Add(entry);
        }

        var plaintext = document.ToByteArray();

        Span<byte> aad = stackalloc byte[AadLength];
        WriteAad(group.Id, targetEpoch, aad);

        var nonce = new byte[NonceLength];
        RandomNumberGenerator.Fill(nonce);

        var ciphertext = cryptoEngine.EncryptAesGcm(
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

    /// <summary>
    /// Decrypts and deserializes a roster blob fetched from the relay.
    /// <paramref name="epoch"/> is the revision the relay reports for the blob. It is bound
    /// into the AES-GCM associated data, so a blob encrypted for a different epoch fails
    /// authentication — a malicious relay cannot replay a stale roster under a newer revision.
    /// </summary>
    public static DomainResult<(string Title, IReadOnlyList<RosterEntry> Entries)> DecryptRoster(
        EncryptedEntriesBlob blob,
        BlobKey blobKey,
        ChannelId channelId,
        EpochNumber epoch,
        ICryptoEngine cryptoEngine)
    {
        ArgumentNullException.ThrowIfNull(blob);
        ArgumentNullException.ThrowIfNull(blobKey);
        ArgumentNullException.ThrowIfNull(cryptoEngine);

        try
        {
            Span<byte> aad = stackalloc byte[AadLength];
            WriteAad(channelId, epoch, aad);

            if (blob.Length <= NonceLength + AesGcmTagLength)
            {
                return DomainResult<(string, IReadOnlyList<RosterEntry>)>.Failure(
                    new DomainError("ROSTER_DECODE_FAILED", "Roster blob is too short to contain a nonce and authentication tag."));
            }

            var plaintext = cryptoEngine.DecryptAesGcm(
                blobKey.Span,
                blob.Span[..NonceLength],
                blob.Span[NonceLength..],
                aad);
            var document = GroupRosterDocument.Parser.ParseFrom(plaintext);

            var entries = document.Entries
                .Select(e => new RosterEntry(
                    PublicIdentityId.FromBytes(e.MemberId.Span),
                    (ChannelRole)e.Role,
                    e.MembershipStatus,
                    e.InvitedBy.Length == 16 ? PublicIdentityId.FromBytes(e.InvitedBy.Span) : null))
                .ToArray();

            return DomainResult<(string, IReadOnlyList<RosterEntry>)>.Success(
                (document.Title, entries));
        }
        catch (Exception ex)
        {
            return DomainResult<(string, IReadOnlyList<RosterEntry>)>.Failure(
                new DomainError("ROSTER_DECODE_FAILED", $"Failed to decrypt or decode roster blob: {ex.Message}"));
        }
    }

    private const int NonceLength = 12;
    private const int AesGcmTagLength = 16;
    // AAD binds the blob to exactly one (channel, epoch) pair: 16-byte ChannelId followed
    // by the 4-byte little-endian epoch. The random nonce stays safe against concurrent
    // EPOCH_CONFLICT races while the epoch binding cryptographically prevents cross-epoch
    // blob replay by a malicious relay.
    private const int AadLength = 20;

    private static void WriteAad(ChannelId channelId, EpochNumber epoch, Span<byte> destination)
    {
        channelId.TryWriteBytes(destination[..16]);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[16..20], epoch.Value);
    }

    private static RosterMembershipStatus DescribeStatus(ChannelMember member)
    {
        return member.State switch
        {
            MembershipState.Active => RosterMembershipStatus.Active,
            MembershipState.Invited => RosterMembershipStatus.Invited,
            MembershipState.Declined => RosterMembershipStatus.Declined,
            MembershipState.Expired => RosterMembershipStatus.Expired,
            _ => RosterMembershipStatus.Unknown
        };
    }
}
