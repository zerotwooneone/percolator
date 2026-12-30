using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Serialization.GroupWire;

namespace Percolator.Infrastructure.Serialization;

/// <summary>
/// Protobuf + AES-256-GCM adapter for <see cref="IGroupWireCodec"/>.
/// Each group field is encrypted independently with a fresh CSPRNG 12-byte nonce and
/// epoch-independent slot-bound AAD so untouched fields survive subsequent epoch bumps
/// and a malicious relay cannot transplant ciphertexts across fields or member slots.
/// </summary>
public sealed class ProtobufGroupWireCodec : IGroupWireCodec
{
    private const int NonceLength = 12;
    private const int AesGcmTagLength = 16;
    private const int FieldAadLength = 17;
    private const int MemberProfileAadLength = 82;
    private const int TitleBucketSize = 256;
    private const int MaxPaddedTitleBytes = 2048;
    private const int TimerPlaintextLength = 5;
    private const int MemberProfilePlaintextLength = 132;

    private const byte AadTagTitle = 0x01;
    private const byte AadTagTimer = 0x02;
    private const byte AadTagMemberProfile = 0x03;
    private const byte AadTagAvatar = 0x04;
    private const byte AadTagDescription = 0x05;

    private readonly ICryptoEngine _cryptoEngine;

    public ProtobufGroupWireCodec(ICryptoEngine cryptoEngine)
    {
        _cryptoEngine = cryptoEngine ?? throw new ArgumentNullException(nameof(cryptoEngine));
    }

    public EncryptedFieldBytes EncryptTitle(string title, BlobKey blobKey, ChannelId channelId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(blobKey);

        var utf8Len = Encoding.UTF8.GetByteCount(title);
        var paddedContentLen = ((4 + utf8Len + TitleBucketSize - 1) / TitleBucketSize) * TitleBucketSize;
        if (paddedContentLen > MaxPaddedTitleBytes)
        {
            throw new ArgumentException($"Title exceeds maximum padded length of {MaxPaddedTitleBytes} bytes.", nameof(title));
        }

        var paddingLen = (uint)(paddedContentLen - 4 - utf8Len);
        var plaintext = new byte[paddedContentLen];
        try
        {
            BinaryPrimitives.WriteUInt32BigEndian(plaintext.AsSpan(0, 4), paddingLen);
            Encoding.UTF8.GetBytes(title, plaintext.AsSpan(4, utf8Len));

            Span<byte> aad = stackalloc byte[FieldAadLength];
            WriteFieldAad(channelId, AadTagTitle, aad);
            return SealField(blobKey, plaintext, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public DomainResult<string> DecryptTitle(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        ArgumentNullException.ThrowIfNull(blobKey);

        byte[]? plaintext = null;
        try
        {
            if (ciphertext.Length <= NonceLength + AesGcmTagLength)
            {
                return DomainResult<string>.Failure(new DomainError("TITLE_DECODE_FAILED", "Title ciphertext is too short."));
            }

            Span<byte> aad = stackalloc byte[FieldAadLength];
            WriteFieldAad(channelId, AadTagTitle, aad);
            plaintext = OpenField(blobKey, ciphertext, aad);

            if (plaintext.Length < 4)
            {
                return DomainResult<string>.Failure(new DomainError("TITLE_DECODE_FAILED", "Title plaintext is missing padding header."));
            }

            var paddingLen = BinaryPrimitives.ReadUInt32BigEndian(plaintext.AsSpan(0, 4));
            if (paddingLen > plaintext.Length - 4)
            {
                return DomainResult<string>.Failure(new DomainError("TITLE_DECODE_FAILED", "Title padding length is out of bounds."));
            }

            var utf8Len = plaintext.Length - 4 - (int)paddingLen;
            var title = Encoding.UTF8.GetString(plaintext.AsSpan(4, utf8Len));
            if (string.IsNullOrWhiteSpace(title))
            {
                return DomainResult<string>.Failure(new DomainError("TITLE_DECODE_FAILED", "Decoded group title cannot be empty."));
            }

            return DomainResult<string>.Success(title);
        }
        catch (Exception ex)
        {
            return DomainResult<string>.Failure(new DomainError("TITLE_DECODE_FAILED", $"Failed to decrypt or decode title: {ex.Message}"));
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    public EncryptedFieldBytes EncryptAvatar(EncryptedGroupAvatar avatar, BlobKey blobKey, ChannelId channelId)
    {
        ArgumentNullException.ThrowIfNull(avatar);
        ArgumentNullException.ThrowIfNull(blobKey);
        if (avatar.SerializedReference is not { Length: > 0 })
        {
            throw new ArgumentException("Avatar serialized reference cannot be empty.", nameof(avatar));
        }

        // Only the serialized blob-reference payload is sealed; the VO's metadata
        // fields are rehydrated from the parsed payload on decrypt.
        Span<byte> aad = stackalloc byte[FieldAadLength];
        WriteFieldAad(channelId, AadTagAvatar, aad);
        return SealField(blobKey, avatar.SerializedReference, aad);
    }

    public DomainResult<EncryptedGroupAvatar> DecryptAvatar(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        ArgumentNullException.ThrowIfNull(blobKey);

        byte[]? plaintext = null;
        try
        {
            if (ciphertext.Length <= NonceLength + AesGcmTagLength)
            {
                return DomainResult<EncryptedGroupAvatar>.Failure(
                    new DomainError("AVATAR_DECODE_FAILED", "Avatar ciphertext is too short."));
            }

            Span<byte> aad = stackalloc byte[FieldAadLength];
            WriteFieldAad(channelId, AadTagAvatar, aad);
            plaintext = OpenField(blobKey, ciphertext, aad);

            var proto = Infrastructure2.Protos.BlobReferenceProto.Parser.ParseFrom(plaintext);
            var avatar = new EncryptedGroupAvatar(
                plaintext,
                proto.PlaintextSizeBytes,
                proto.MimeType ?? string.Empty,
                proto.HasWidth ? proto.Width : null,
                proto.HasHeight ? proto.Height : null);

            // plaintext is handed off as SerializedReference — not zeroed on success.
            return DomainResult<EncryptedGroupAvatar>.Success(avatar);
        }
        catch (Exception ex)
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }

            return DomainResult<EncryptedGroupAvatar>.Failure(
                new DomainError("AVATAR_DECODE_FAILED", $"Failed to decrypt or decode avatar: {ex.Message}"));
        }
    }

    public EncryptedFieldBytes EncryptDescription(string description, BlobKey blobKey, ChannelId channelId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(blobKey);

        var utf8Len = Encoding.UTF8.GetByteCount(description);
        var paddedContentLen = ((4 + utf8Len + TitleBucketSize - 1) / TitleBucketSize) * TitleBucketSize;
        if (paddedContentLen > MaxPaddedTitleBytes)
        {
            throw new ArgumentException($"Description exceeds maximum padded length of {MaxPaddedTitleBytes} bytes.", nameof(description));
        }

        var paddingLen = (uint)(paddedContentLen - 4 - utf8Len);
        var plaintext = new byte[paddedContentLen];
        try
        {
            BinaryPrimitives.WriteUInt32BigEndian(plaintext.AsSpan(0, 4), paddingLen);
            Encoding.UTF8.GetBytes(description, plaintext.AsSpan(4, utf8Len));

            Span<byte> aad = stackalloc byte[FieldAadLength];
            WriteFieldAad(channelId, AadTagDescription, aad);
            return SealField(blobKey, plaintext, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public DomainResult<string> DecryptDescription(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        ArgumentNullException.ThrowIfNull(blobKey);

        byte[]? plaintext = null;
        try
        {
            if (ciphertext.Length <= NonceLength + AesGcmTagLength)
            {
                return DomainResult<string>.Failure(new DomainError("DESCRIPTION_DECODE_FAILED", "Description ciphertext is too short."));
            }

            Span<byte> aad = stackalloc byte[FieldAadLength];
            WriteFieldAad(channelId, AadTagDescription, aad);
            plaintext = OpenField(blobKey, ciphertext, aad);

            if (plaintext.Length < 4)
            {
                return DomainResult<string>.Failure(new DomainError("DESCRIPTION_DECODE_FAILED", "Description plaintext is missing padding header."));
            }

            var paddingLen = BinaryPrimitives.ReadUInt32BigEndian(plaintext.AsSpan(0, 4));
            if (paddingLen > plaintext.Length - 4)
            {
                return DomainResult<string>.Failure(new DomainError("DESCRIPTION_DECODE_FAILED", "Description padding length is out of bounds."));
            }

            var utf8Len = plaintext.Length - 4 - (int)paddingLen;
            var description = Encoding.UTF8.GetString(plaintext.AsSpan(4, utf8Len));
            if (string.IsNullOrWhiteSpace(description))
            {
                return DomainResult<string>.Failure(new DomainError("DESCRIPTION_DECODE_FAILED", "Decoded group description cannot be empty."));
            }

            return DomainResult<string>.Success(description);
        }
        catch (Exception ex)
        {
            return DomainResult<string>.Failure(new DomainError("DESCRIPTION_DECODE_FAILED", $"Failed to decrypt or decode description: {ex.Message}"));
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    public EncryptedFieldBytes EncryptDisappearingTimer(uint? timerSeconds, BlobKey blobKey, ChannelId channelId)
    {
        ArgumentNullException.ThrowIfNull(blobKey);

        Span<byte> plaintext = stackalloc byte[TimerPlaintextLength];
        try
        {
            if (timerSeconds.HasValue)
            {
                plaintext[0] = 0x01;
                BinaryPrimitives.WriteUInt32LittleEndian(plaintext.Slice(1, 4), timerSeconds.Value);
            }

            Span<byte> aad = stackalloc byte[FieldAadLength];
            WriteFieldAad(channelId, AadTagTimer, aad);
            return SealField(blobKey, plaintext, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public DomainResult<uint?> DecryptDisappearingTimer(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        ArgumentNullException.ThrowIfNull(blobKey);

        byte[]? plaintext = null;
        try
        {
            if (ciphertext.Length != NonceLength + TimerPlaintextLength + AesGcmTagLength)
            {
                return DomainResult<uint?>.Failure(new DomainError("TIMER_DECODE_FAILED", "Timer ciphertext has invalid length."));
            }

            Span<byte> aad = stackalloc byte[FieldAadLength];
            WriteFieldAad(channelId, AadTagTimer, aad);
            plaintext = OpenField(blobKey, ciphertext, aad);

            if (plaintext.Length != TimerPlaintextLength || plaintext[0] > 1)
            {
                return DomainResult<uint?>.Failure(new DomainError("TIMER_DECODE_FAILED", "Timer plaintext flag is invalid."));
            }

            if (plaintext[0] == 0)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(plaintext.AsSpan(1, 4)) != 0)
                {
                    return DomainResult<uint?>.Failure(new DomainError("TIMER_DECODE_FAILED", "Disabled timer must have zero trailing bytes."));
                }

                return DomainResult<uint?>.Success(null);
            }

            var seconds = BinaryPrimitives.ReadUInt32LittleEndian(plaintext.AsSpan(1, 4));
            if (!DisappearingMessageTimerRules.TryNormalize(seconds, out var normalized))
            {
                return DomainResult<uint?>.Failure(new DomainError("TIMER_DECODE_FAILED", "Disappearing message timer is out of valid range."));
            }

            return DomainResult<uint?>.Success(normalized);
        }
        catch (Exception ex)
        {
            return DomainResult<uint?>.Failure(new DomainError("TIMER_DECODE_FAILED", $"Failed to decrypt or decode timer: {ex.Message}"));
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    public EncryptedFieldBytes EncryptMemberProfile(
        GroupMemberProfileCredential credential,
        BlobKey blobKey,
        ChannelId channelId,
        UuidCiphertextBytes memberCiphertext)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(blobKey);
        ArgumentNullException.ThrowIfNull(memberCiphertext);

        Span<byte> plaintext = stackalloc byte[MemberProfilePlaintextLength];
        try
        {
            credential.ProfileKeySpan.CopyTo(plaintext.Slice(0, 32));
            credential.IdentityPublicKey.Span.CopyTo(plaintext.Slice(32, 32));
            BinaryPrimitives.WriteUInt32LittleEndian(plaintext.Slice(64, 4), credential.ProfileRevision);
            credential.CredentialSignatureSpan.CopyTo(plaintext.Slice(68, 64));

            Span<byte> aad = stackalloc byte[MemberProfileAadLength];
            WriteMemberProfileAad(channelId, memberCiphertext, aad);
            return SealField(blobKey, plaintext, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public DomainResult<GroupMemberProfileCredential> DecryptMemberProfile(
        EncryptedFieldBytes ciphertext,
        BlobKey blobKey,
        ChannelId channelId,
        UuidCiphertextBytes memberCiphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        ArgumentNullException.ThrowIfNull(blobKey);
        ArgumentNullException.ThrowIfNull(memberCiphertext);

        byte[]? plaintext = null;
        try
        {
            if (ciphertext.Length != NonceLength + MemberProfilePlaintextLength + AesGcmTagLength)
            {
                return DomainResult<GroupMemberProfileCredential>.Failure(
                    new DomainError("MEMBER_PROFILE_DECODE_FAILED", "Member profile ciphertext has invalid length."));
            }

            Span<byte> aad = stackalloc byte[MemberProfileAadLength];
            WriteMemberProfileAad(channelId, memberCiphertext, aad);
            plaintext = OpenField(blobKey, ciphertext, aad);

            if (plaintext.Length != MemberProfilePlaintextLength)
            {
                return DomainResult<GroupMemberProfileCredential>.Failure(
                    new DomainError("MEMBER_PROFILE_DECODE_FAILED", "Member profile plaintext has invalid length."));
            }

            var revision = BinaryPrimitives.ReadUInt32LittleEndian(plaintext.AsSpan(64, 4));
            if (revision < 1)
            {
                return DomainResult<GroupMemberProfileCredential>.Failure(
                    new DomainError("MEMBER_PROFILE_DECODE_FAILED", "Member profile revision must be >= 1."));
            }

            var cred = new GroupMemberProfileCredential(
                plaintext.AsSpan(0, 32),
                IdentityKey.FromSpan(plaintext.AsSpan(32, 32)),
                revision,
                plaintext.AsSpan(68, 64));
            return DomainResult<GroupMemberProfileCredential>.Success(cred);
        }
        catch (Exception ex)
        {
            return DomainResult<GroupMemberProfileCredential>.Failure(
                new DomainError("MEMBER_PROFILE_DECODE_FAILED", $"Failed to decrypt or decode member profile: {ex.Message}"));
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    public GroupChangeActionsBytes SerializeChangeActions(RelayAppliedMutation applied)
    {
        ArgumentNullException.ThrowIfNull(applied);

        var actions = new GroupChangeActions
        {
            MutationKind = (int)applied.Kind,
            BaseRevision = applied.BaseEpoch.Value,
            NewRevision = applied.NewEpoch.Value,
            ActorUuidCiphertext = ByteString.CopyFrom(applied.ActorCiphertext.Span)
        };
        if (applied.TargetCiphertext is not null)
        {
            actions.TargetUuidCiphertext = ByteString.CopyFrom(applied.TargetCiphertext.Span);
        }
        if (applied.NewRole.HasValue)
        {
            actions.NewRole = (int)applied.NewRole.Value;
        }

        return GroupChangeActionsBytes.FromSpan(actions.ToByteArray());
    }

    public DomainResult<GroupChangeActionsDocument> DeserializeChangeActions(GroupChangeActionsBytes actions)
    {
        ArgumentNullException.ThrowIfNull(actions);

        try
        {
            var wire = GroupChangeActions.Parser.ParseFrom(actions.Span);
            if (wire.MutationKind == 0)
            {
                return DomainResult<GroupChangeActionsDocument>.Failure(
                    new DomainError("ACTIONS_DECODE_FAILED", "Group change actions are missing the required mutation_kind."));
            }

            return DomainResult<GroupChangeActionsDocument>.Success(new GroupChangeActionsDocument(
                (GroupLedgerMutationKind)wire.MutationKind,
                new EpochNumber(wire.BaseRevision),
                new EpochNumber(wire.NewRevision),
                UuidCiphertextBytes.FromSpan(wire.ActorUuidCiphertext.Span),
                wire.HasTargetUuidCiphertext ? UuidCiphertextBytes.FromSpan(wire.TargetUuidCiphertext.Span) : null,
                wire.HasNewRole ? (ChannelRole)wire.NewRole : null));
        }
        catch (Exception ex)
        {
            return DomainResult<GroupChangeActionsDocument>.Failure(
                new DomainError("ACTIONS_DECODE_FAILED", $"Failed to decode group change actions: {ex.Message}"));
        }
    }

    public DomainResult<GroupChangeActionsDocument> DeserializeSignedChangeActions(SignedGroupChangeBytes signedChange)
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

    public DomainResult<GroupChangeActionsDocument> VerifyAndDeserializeSignedChangeActions(
        SignedGroupChangeBytes signedChange,
        ChannelId channelId,
        IdentityKey relaySigningPublicKey,
        ICryptoEngine cryptoEngine)
    {
        ArgumentNullException.ThrowIfNull(signedChange);
        ArgumentNullException.ThrowIfNull(relaySigningPublicKey);
        ArgumentNullException.ThrowIfNull(cryptoEngine);

        GroupChange change;
        try
        {
            change = GroupChange.Parser.ParseFrom(signedChange.Span);
        }
        catch (Exception ex)
        {
            return DomainResult<GroupChangeActionsDocument>.Failure(
                new DomainError("ACTIONS_DECODE_FAILED", $"Failed to decode signed group change: {ex.Message}"));
        }

        if (change.ServerSignature.Length != 64)
        {
            return DomainResult<GroupChangeActionsDocument>.Failure(
                new DomainError("INVALID_SERVER_SIGNATURE", "GroupChange relay notary signature must be 64 bytes."));
        }

        var docResult = DeserializeChangeActions(GroupChangeActionsBytes.FromSpan(change.Actions.Span));
        if (docResult.IsFailure)
        {
            return docResult;
        }

        var doc = docResult.Value!;
        var payload = new byte[20 + change.Actions.Length];
        channelId.TryWriteBytes(payload.AsSpan(0, 16));
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(16, 4), doc.NewRevision.Value);
        change.Actions.Span.CopyTo(payload.AsSpan(20));

        if (!cryptoEngine.VerifyEd25519Signature(relaySigningPublicKey, payload, change.ServerSignature.Span))
        {
            return DomainResult<GroupChangeActionsDocument>.Failure(
                new DomainError("INVALID_SERVER_SIGNATURE", "GroupChange relay notary signature failed verification."));
        }

        return docResult;
    }

    private EncryptedFieldBytes SealField(BlobKey blobKey, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> aad)
    {
        Span<byte> nonce = stackalloc byte[NonceLength];
        RandomNumberGenerator.Fill(nonce);

        var ciphertext = _cryptoEngine.EncryptAesGcm(blobKey.Span, nonce, plaintext, aad);
        var combined = new byte[NonceLength + ciphertext.Length];
        nonce.CopyTo(combined.AsSpan(0, NonceLength));
        ciphertext.CopyTo(combined.AsSpan(NonceLength));
        return EncryptedFieldBytes.FromSpan(combined);
    }

    private byte[] OpenField(BlobKey blobKey, EncryptedFieldBytes ciphertext, ReadOnlySpan<byte> aad)
    {
        return _cryptoEngine.DecryptAesGcm(
            blobKey.Span,
            ciphertext.Span[..NonceLength],
            ciphertext.Span[NonceLength..],
            aad);
    }

    private static void WriteFieldAad(ChannelId channelId, byte tag, Span<byte> destination17)
    {
        channelId.TryWriteBytes(destination17[..16]);
        destination17[16] = tag;
    }

    private static void WriteMemberProfileAad(ChannelId channelId, UuidCiphertextBytes memberCiphertext, Span<byte> destination82)
    {
        channelId.TryWriteBytes(destination82[..16]);
        destination82[16] = AadTagMemberProfile;
        memberCiphertext.Span.CopyTo(destination82.Slice(17, 65));
    }
}
