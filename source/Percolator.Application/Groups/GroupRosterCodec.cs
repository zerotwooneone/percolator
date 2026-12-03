using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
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
/// The roster is serialized and encrypted with the group blob key; the relay only ever
/// stores the opaque ciphertext. All group members share this encoding so any member can
/// decrypt and reconcile local state. The AES-GCM nonce is derived from the blob key and
/// the epoch the blob is stored at, preventing nonce reuse across revisions.
/// </summary>
public static class GroupRosterCodec
{
    public sealed record RosterEntry(
        PublicIdentityId MemberId,
        ChannelRole Role,
        string MembershipStatus,
        Guid? InvitedBy = null);

    private sealed record RosterDocument(
        string Title,
        WireEntry[] Entries);

    // Primitive wire shape: System.Text.Json cannot round-trip domain value objects reliably.
    private sealed record WireEntry(
        Guid MemberId,
        int Role,
        string MembershipStatus,
        Guid? InvitedBy);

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
        var entries = group.Members
            .Where(m => m.IsActive || m.IsInvited)
            .Select(m => new RosterEntry(
                m.Id,
                m.Role,
                DescribeStatus(m),
                m.State is MembershipState.Invited invited ? invited.InvitedBy.Value : null))
            .ToArray();

        var wireEntries = entries
            .Select(e => new WireEntry(e.MemberId.Value, (int)e.Role, e.MembershipStatus, e.InvitedBy))
            .ToArray();
        var document = new RosterDocument(group.Name, wireEntries);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(document);

        Span<byte> channelIdBytes = stackalloc byte[16];
        group.Id.TryWriteBytes(channelIdBytes);

        var ciphertext = cryptoEngine.EncryptAesGcm(
            blobKey.Span,
            DeriveNonce(blobKey.Span, targetEpoch),
            plaintext,
            channelIdBytes);
        return EncryptedEntriesBlob.FromSpan(ciphertext);
    }

    /// <summary>
    /// Decrypts and deserializes a roster blob fetched from the relay.
    /// <paramref name="epoch"/> is the revision the relay reports for the blob.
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
            Span<byte> channelIdBytes = stackalloc byte[16];
            channelId.TryWriteBytes(channelIdBytes);

            var plaintext = cryptoEngine.DecryptAesGcm(
                blobKey.Span,
                DeriveNonce(blobKey.Span, epoch),
                blob.Span,
                channelIdBytes);
            var document = JsonSerializer.Deserialize<RosterDocument>(plaintext);
            if (document is null || document.Entries is null)
            {
                return DomainResult<(string, IReadOnlyList<RosterEntry>)>.Failure(
                    new DomainError("ROSTER_DECODE_FAILED", "Roster document deserialized to null."));
            }

            var entries = document.Entries
                .Select(e => new RosterEntry(
                    new PublicIdentityId(e.MemberId),
                    (ChannelRole)e.Role,
                    e.MembershipStatus,
                    e.InvitedBy))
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

    private static byte[] DeriveNonce(ReadOnlySpan<byte> keyBytes, EpochNumber epoch)
    {
        Span<byte> buffer = stackalloc byte[36];
        keyBytes.CopyTo(buffer);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer[32..], epoch.Value);

        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(buffer, hash);
        return hash[..12].ToArray();
    }

    private static string DescribeStatus(ChannelMember member)
    {
        return member.State switch
        {
            MembershipState.Active => "Active",
            MembershipState.Invited => "Invited",
            MembershipState.Declined => "Declined",
            MembershipState.Expired => "Expired",
            _ => "Unknown"
        };
    }
}
