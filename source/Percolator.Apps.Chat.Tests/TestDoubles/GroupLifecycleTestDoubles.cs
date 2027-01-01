using System.Security.Cryptography;
using System.Text;
using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities.Model;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

/// <summary>
/// Deterministic ZK group crypto fake: derivations are simple keyed copies sufficient
/// for round-tripping through the roster codec in tests.
/// </summary>
public sealed class FakeZkGroupCryptoOperations : IZkGroupCryptoOperations
{
    public ZkGroupKeyMaterial GenerateGroupMaterial()
    {
        var masterBytes = new byte[32];
        masterBytes[0] = 0xA1;
        var masterKey = GroupMasterKey.FromSpan(masterBytes);
        return new ZkGroupKeyMaterial(masterKey, DerivePublicParams(masterKey), DeriveBlobKey(masterKey));
    }

    public ZkGroupPublicParams DerivePublicParams(GroupMasterKey masterKey)
    {
        var bytes = new byte[64];
        masterKey.Span.CopyTo(bytes.AsSpan(0, 32));
        return ZkGroupPublicParams.FromSpan(bytes);
    }

    public BlobKey DeriveBlobKey(GroupMasterKey masterKey)
    {
        var bytes = new byte[32];
        for (var i = 0; i < 32; i++)
        {
            bytes[i] = (byte)(masterKey.Span[i] ^ 0x5C);
        }

        return BlobKey.FromSpan(bytes);
    }

    public UuidCiphertextBytes EncryptAci(GroupMasterKey masterKey, PublicIdentityId aci)
    {
        var bytes = new byte[65];
        bytes[0] = 0x01;
        aci.TryWriteBytes(bytes.AsSpan(1, 16));
        masterKey.Span.Slice(0, 16).CopyTo(bytes.AsSpan(17, 16));
        return UuidCiphertextBytes.FromSpan(bytes);
    }

    public DomainResult<PublicIdentityId> DecryptAci(GroupMasterKey masterKey, UuidCiphertextBytes ciphertext)
    {
        if (ciphertext.Length != 65 || ciphertext.Span[0] != 0x01)
        {
            return DomainResult<PublicIdentityId>.Failure(new DomainError(
                "UUID_CIPHERTEXT_INVALID", "The fake UUID ciphertext is malformed."));
        }

        return DomainResult<PublicIdentityId>.Success(
            PublicIdentityId.FromBytes(ciphertext.Span.Slice(1, 16).ToArray()));
    }
}

public sealed class FakeZkProofEngine : IZkProofEngine
{
    public int ReceiveCount { get; private set; }
    public int PresentCount { get; private set; }
    public DomainError? ReceiveErrorToReturn { get; set; }

    public DomainResult<AuthCredentialBytes> ReceiveAuthCredential(
        AuthCredentialResponseBytes response,
        PublicIdentityId aci,
        ulong redemptionTimeEpochSeconds,
        ServerPublicParamsBytes serverPublicParams)
    {
        ReceiveCount++;
        if (ReceiveErrorToReturn.HasValue)
        {
            return DomainResult<AuthCredentialBytes>.Failure(ReceiveErrorToReturn.Value);
        }

        var bytes = new byte[64];
        response.Span[..Math.Min(response.Length, 32)].CopyTo(bytes);
        aci.TryWriteBytes(bytes.AsSpan(32, 16));
        BitConverter.TryWriteBytes(bytes.AsSpan(48, 8), redemptionTimeEpochSeconds);
        return DomainResult<AuthCredentialBytes>.Success(AuthCredentialBytes.FromSpan(bytes));
    }

    public ZkPresentationBytes PresentAuthCredential(
        AuthCredentialBytes credential,
        ServerPublicParamsBytes serverPublicParams,
        GroupMasterKey groupMasterKey)
    {
        PresentCount++;
        var bytes = new byte[96];
        bytes[0] = 0x01;
        credential.Span.Slice(32, 16).CopyTo(bytes.AsSpan(1, 16));
        groupMasterKey.Span.Slice(0, 16).CopyTo(bytes.AsSpan(17, 16));
        serverPublicParams.Span[..Math.Min(serverPublicParams.Length, 31)].CopyTo(bytes.AsSpan(65, 31));
        return ZkPresentationBytes.FromSpan(bytes);
    }

    public DomainResult<IReadOnlyList<GroupSendEndorsementBytes>> ReceiveGroupSendEndorsements(
        GroupSendEndorsementsResponseBytes response,
        IReadOnlyList<PublicIdentityId> memberIds,
        DateTimeOffset utcNow,
        GroupMasterKey groupMasterKey,
        ServerPublicParamsBytes serverPublicParams)
    {
        var endorsements = memberIds
            .Select(id => GroupSendEndorsementBytes.FromSpan(id.Value.ToByteArray()))
            .ToList();
        return DomainResult<IReadOnlyList<GroupSendEndorsementBytes>>.Success(endorsements);
    }

    public DomainResult<GroupSendEndorsementBytes> CombineGroupSendEndorsements(
        IReadOnlyList<GroupSendEndorsementBytes> endorsements)
    {
        return endorsements.Count > 0
            ? DomainResult<GroupSendEndorsementBytes>.Success(endorsements[0])
            : DomainResult<GroupSendEndorsementBytes>.Failure(new DomainError("NO_ENDORSEMENTS", "No endorsements to combine."));
    }

    public DomainResult<GroupSendEndorsementBytes> RemoveGroupSendEndorsement(
        GroupSendEndorsementBytes combined,
        GroupSendEndorsementBytes toRemove)
    {
        return DomainResult<GroupSendEndorsementBytes>.Success(combined);
    }

    public DomainResult<GroupSendFullTokenBytes> CreateGroupSendFullToken(
        GroupSendEndorsementBytes endorsement,
        GroupMasterKey groupMasterKey,
        ulong expirationEpochSeconds)
    {
        var bytes = new byte[64];
        endorsement.Span[..Math.Min(endorsement.Length, 32)].CopyTo(bytes);
        BitConverter.TryWriteBytes(bytes.AsSpan(32, 8), expirationEpochSeconds);
        return DomainResult<GroupSendFullTokenBytes>.Success(GroupSendFullTokenBytes.FromSpan(bytes));
    }

    public DomainResult<ulong> GetGroupSendEndorsementsExpiration(GroupSendEndorsementsResponseBytes response)
    {
        return DomainResult<ulong>.Success(ulong.MaxValue);
    }
}

public sealed class FakeZkGroupVerifier : IZkGroupVerifier
{
    public DomainResult<UuidCiphertextBytes> VerifyPresentation(
        ZkPresentationBytes presentation,
        ServerSecretParamsBytes serverSecretParams,
        ZkGroupPublicParams groupPublicParams,
        DateTimeOffset utcNow)
    {
        if (presentation.Length < 65 || presentation.Span[0] != 0x01)
        {
            return DomainResult<UuidCiphertextBytes>.Failure(new DomainError(
                "INVALID_ZK_PROOF", "Fake ZK presentation is malformed."));
        }

        return DomainResult<UuidCiphertextBytes>.Success(
            UuidCiphertextBytes.FromSpan(presentation.Span.Slice(0, 65)));
    }

    public ulong GetDefaultGroupSendEndorsementExpiration(DateTimeOffset utcNow) => ulong.MaxValue;

    public DomainResult<GroupSendEndorsementsResponseBytes> IssueGroupSendEndorsements(
        ServerSecretParamsBytes serverSecretParams,
        IReadOnlyList<UuidCiphertextBytes> memberUuidCiphertexts,
        ulong expirationEpochSeconds) =>
        DomainResult<GroupSendEndorsementsResponseBytes>.Success(
            GroupSendEndorsementsResponseBytes.FromSpan(new byte[32]));

    public bool VerifyGroupSendFullToken(
        GroupSendFullTokenBytes fullToken,
        IReadOnlyList<PublicIdentityId> recipientAcis,
        DateTimeOffset utcNow,
        ServerSecretParamsBytes serverSecretParams) => true;
}

/// <summary>
/// Wire-format-agnostic fake for <see cref="IGroupWireCodec"/>. Uses a trivial symmetric
/// binary encoding with slot-bound AAD checks so lifecycle tests exercise per-field
/// encryption without coupling to the infrastructure protobuf format.
/// </summary>
public sealed class FakeGroupWireCodec : IGroupWireCodec
{
    public EncryptedFieldBytes EncryptTitle(string title, BlobKey blobKey, ChannelId channelId)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)0x01);
        writer.Write(channelId.ToByteArray());
        writer.Write(title);
        writer.Flush();
        return EncryptedFieldBytes.FromSpan(stream.ToArray());
    }

    public DomainResult<string> DecryptTitle(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId)
    {
        try
        {
            using var stream = new MemoryStream(ciphertext.Span.ToArray());
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadByte() != 0x01 || ChannelId.FromBytes(reader.ReadBytes(16)) != channelId)
            {
                return DomainResult<string>.Failure(new DomainError("TITLE_DECODE_FAILED", "Title AAD mismatch."));
            }

            return DomainResult<string>.Success(reader.ReadString());
        }
        catch (Exception ex)
        {
            return DomainResult<string>.Failure(new DomainError("TITLE_DECODE_FAILED", ex.Message));
        }
    }

    public EncryptedFieldBytes EncryptAvatar(EncryptedGroupAvatar avatar, BlobKey blobKey, ChannelId channelId)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)0x04);
        writer.Write(channelId.ToByteArray());
        writer.Write(avatar.SerializedReference.Length);
        writer.Write(avatar.SerializedReference);
        writer.Write(avatar.PlaintextSizeBytes);
        writer.Write(avatar.MimeType);
        writer.Write(avatar.Width ?? -1);
        writer.Write(avatar.Height ?? -1);
        writer.Flush();
        return EncryptedFieldBytes.FromSpan(stream.ToArray());
    }

    public DomainResult<EncryptedGroupAvatar> DecryptAvatar(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId)
    {
        try
        {
            using var stream = new MemoryStream(ciphertext.Span.ToArray());
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadByte() != 0x04 || ChannelId.FromBytes(reader.ReadBytes(16)) != channelId)
            {
                return DomainResult<EncryptedGroupAvatar>.Failure(new DomainError("AVATAR_DECODE_FAILED", "Avatar AAD mismatch."));
            }

            var refLen = reader.ReadInt32();
            var serialized = reader.ReadBytes(refLen);
            var size = reader.ReadInt64();
            var mime = reader.ReadString();
            var width = reader.ReadInt32();
            var height = reader.ReadInt32();
            return DomainResult<EncryptedGroupAvatar>.Success(new EncryptedGroupAvatar(
                serialized,
                size,
                mime,
                width >= 0 ? width : null,
                height >= 0 ? height : null));
        }
        catch (Exception ex)
        {
            return DomainResult<EncryptedGroupAvatar>.Failure(new DomainError("AVATAR_DECODE_FAILED", ex.Message));
        }
    }

    public EncryptedFieldBytes EncryptDescription(string description, BlobKey blobKey, ChannelId channelId)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)0x05);
        writer.Write(channelId.ToByteArray());
        writer.Write(description);
        writer.Flush();
        return EncryptedFieldBytes.FromSpan(stream.ToArray());
    }

    public DomainResult<string> DecryptDescription(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId)
    {
        try
        {
            using var stream = new MemoryStream(ciphertext.Span.ToArray());
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadByte() != 0x05 || ChannelId.FromBytes(reader.ReadBytes(16)) != channelId)
            {
                return DomainResult<string>.Failure(new DomainError("DESCRIPTION_DECODE_FAILED", "Description AAD mismatch."));
            }

            return DomainResult<string>.Success(reader.ReadString());
        }
        catch (Exception ex)
        {
            return DomainResult<string>.Failure(new DomainError("DESCRIPTION_DECODE_FAILED", ex.Message));
        }
    }

    public EncryptedFieldBytes EncryptDisappearingTimer(uint? timerSeconds, BlobKey blobKey, ChannelId channelId)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)0x02);
        writer.Write(channelId.ToByteArray());
        writer.Write(timerSeconds.HasValue);
        writer.Write(timerSeconds ?? 0u);
        writer.Flush();
        return EncryptedFieldBytes.FromSpan(stream.ToArray());
    }

    public DomainResult<uint?> DecryptDisappearingTimer(EncryptedFieldBytes ciphertext, BlobKey blobKey, ChannelId channelId)
    {
        try
        {
            using var stream = new MemoryStream(ciphertext.Span.ToArray());
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadByte() != 0x02 || ChannelId.FromBytes(reader.ReadBytes(16)) != channelId)
            {
                return DomainResult<uint?>.Failure(new DomainError("TIMER_DECODE_FAILED", "Timer AAD mismatch."));
            }

            var hasValue = reader.ReadBoolean();
            var value = reader.ReadUInt32();
            return DomainResult<uint?>.Success(hasValue ? value : null);
        }
        catch (Exception ex)
        {
            return DomainResult<uint?>.Failure(new DomainError("TIMER_DECODE_FAILED", ex.Message));
        }
    }

    public EncryptedFieldBytes EncryptMemberProfile(
        GroupMemberProfileCredential credential,
        BlobKey blobKey,
        ChannelId channelId,
        UuidCiphertextBytes memberCiphertext)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)0x03);
        writer.Write(channelId.ToByteArray());
        writer.Write(memberCiphertext.Span);
        writer.Write(credential.ProfileKeySpan);
        writer.Write(credential.IdentityPublicKey.Span);
        writer.Write(credential.ProfileRevision);
        writer.Write(credential.CredentialSignatureSpan);
        writer.Flush();
        return EncryptedFieldBytes.FromSpan(stream.ToArray());
    }

    public DomainResult<GroupMemberProfileCredential> DecryptMemberProfile(
        EncryptedFieldBytes ciphertext,
        BlobKey blobKey,
        ChannelId channelId,
        UuidCiphertextBytes memberCiphertext)
    {
        try
        {
            using var stream = new MemoryStream(ciphertext.Span.ToArray());
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadByte() != 0x03 ||
                ChannelId.FromBytes(reader.ReadBytes(16)) != channelId ||
                !reader.ReadBytes(65).AsSpan().SequenceEqual(memberCiphertext.Span))
            {
                return DomainResult<GroupMemberProfileCredential>.Failure(
                    new DomainError("MEMBER_PROFILE_DECODE_FAILED", "Member profile AAD mismatch."));
            }

            var pk = reader.ReadBytes(32);
            var ik = IdentityKey.FromSpan(reader.ReadBytes(32));
            var rev = reader.ReadUInt32();
            var sig = reader.ReadBytes(64);
            return DomainResult<GroupMemberProfileCredential>.Success(
                new GroupMemberProfileCredential(pk, ik, rev, sig));
        }
        catch (Exception ex)
        {
            return DomainResult<GroupMemberProfileCredential>.Failure(
                new DomainError("MEMBER_PROFILE_DECODE_FAILED", ex.Message));
        }
    }

    public GroupChangeActionsBytes SerializeChangeActions(RelayAppliedMutation applied)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((int)applied.Kind);
        writer.Write(applied.BaseEpoch.Value);
        writer.Write(applied.NewEpoch.Value);
        writer.Write(applied.ActorCiphertext.Span);
        writer.Write(applied.TargetCiphertext is not null);
        if (applied.TargetCiphertext is not null)
        {
            writer.Write(applied.TargetCiphertext.Span);
        }

        writer.Write(applied.NewRole.HasValue);
        if (applied.NewRole.HasValue)
        {
            writer.Write((int)applied.NewRole.Value);
        }

        writer.Flush();
        return GroupChangeActionsBytes.FromSpan(stream.ToArray());
    }

    public DomainResult<GroupChangeActionsDocument> DeserializeChangeActions(GroupChangeActionsBytes actions)
    {
        try
        {
            using var stream = new MemoryStream(actions.Span.ToArray());
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            var kind = (GroupLedgerMutationKind)reader.ReadInt32();
            var baseRev = new EpochNumber(reader.ReadUInt32());
            var newRev = new EpochNumber(reader.ReadUInt32());
            var actor = UuidCiphertextBytes.FromSpan(reader.ReadBytes(65));
            var target = reader.ReadBoolean() ? UuidCiphertextBytes.FromSpan(reader.ReadBytes(65)) : null;
            ChannelRole? role = reader.ReadBoolean() ? (ChannelRole)reader.ReadInt32() : null;
            return DomainResult<GroupChangeActionsDocument>.Success(
                new GroupChangeActionsDocument(kind, baseRev, newRev, actor, target, role));
        }
        catch (Exception ex)
        {
            return DomainResult<GroupChangeActionsDocument>.Failure(
                new DomainError("ACTIONS_DECODE_FAILED", ex.Message));
        }
    }

    public DomainResult<GroupChangeActionsDocument> DeserializeSignedChangeActions(SignedGroupChangeBytes signedChange)
        => DeserializeChangeActions(GroupChangeActionsBytes.FromSpan(signedChange.Span));

    public DomainResult<GroupChangeActionsDocument> VerifyAndDeserializeSignedChangeActions(
        SignedGroupChangeBytes signedChange,
        ChannelId channelId,
        IdentityKey relaySigningPublicKey,
        ICryptoEngine cryptoEngine)
        => DeserializeSignedChangeActions(signedChange);
}

public sealed class InMemoryAuthCredentialStore : IAuthCredentialStore
{
    private readonly Dictionary<(PublicIdentityId, PublicIdentityId, ulong), CachedAuthCredential> _credentials = [];

    public int GetCount { get; private set; }
    public int SaveCount { get; private set; }

    public Task<CachedAuthCredential?> GetAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        ulong redemptionTimeEpochSeconds,
        CancellationToken ct = default)
    {
        GetCount++;
        _credentials.TryGetValue((relayIdentityId, ownerIdentityId, redemptionTimeEpochSeconds), out var credential);
        return Task.FromResult(credential);
    }

    public Task SaveAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        CachedAuthCredential credential,
        CancellationToken ct = default)
    {
        SaveCount++;
        _credentials[(relayIdentityId, ownerIdentityId, credential.RedemptionTimeEpochSeconds)] = credential;
        return Task.CompletedTask;
    }
}

public sealed class FakeRelayAuthCredentialClient : IRelayAuthCredentialClient
{
    public int IssueCallCount { get; private set; }
    public ulong? LastRedemptionTimeEpochSeconds { get; private set; }
    public DomainError? ErrorToReturn { get; set; }

    public Task<DomainResult<AuthCredentialIssuanceResult>> IssueAuthCredentialAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        ulong redemptionTimeEpochSeconds,
        CancellationToken ct = default)
    {
        IssueCallCount++;
        LastRedemptionTimeEpochSeconds = redemptionTimeEpochSeconds;
        if (ErrorToReturn.HasValue)
        {
            return Task.FromResult(DomainResult<AuthCredentialIssuanceResult>.Failure(ErrorToReturn.Value));
        }

        var serverParams = new byte[64];
        serverParams[0] = 0x51;
        var response = new byte[64];
        response[0] = 0x52;
        ownerIdentityId.Value.ToByteArray().CopyTo(response.AsSpan(1, 16));
        BitConverter.TryWriteBytes(response.AsSpan(17, 8), redemptionTimeEpochSeconds);

        return Task.FromResult(DomainResult<AuthCredentialIssuanceResult>.Success(
            new AuthCredentialIssuanceResult(
                ServerPublicParamsBytes.FromSpan(serverParams),
                AuthCredentialResponseBytes.FromSpan(response))));
    }
}

public sealed class FakeRelayDirectory : IRelayDirectory
{
    private readonly Dictionary<RelayEndpoint, PublicIdentityId> _relayIdentities = [];
    private readonly Dictionary<RelayEndpoint, IdentityKey> _relaySigningKeys = [];
    private readonly Dictionary<RelayEndpoint, List<PublicIdentityId>> _links = [];
    private readonly Dictionary<(PublicIdentityId Owner, PublicIdentityId Relay), MailboxTokenTriad> _tokens = [];

    public void SeedLink(RelayEndpoint endpoint, PublicIdentityId ownerIdentityId, PublicIdentityId? relayIdentityId = null)
    {
        if (!_relaySigningKeys.ContainsKey(endpoint))
        {
            _relaySigningKeys[endpoint] = IdentityKey.FromBytes(RandomNumberGenerator.GetBytes(32));
        }

        if (!_relayIdentities.ContainsKey(endpoint))
        {
            _relayIdentities[endpoint] = relayIdentityId ?? RelayRegistration.DeriveRelayIdentityId(_relaySigningKeys[endpoint]);
        }

        if (!_links.TryGetValue(endpoint, out var owners))
        {
            owners = [];
            _links[endpoint] = owners;
        }

        if (!owners.Contains(ownerIdentityId))
        {
            owners.Add(ownerIdentityId);
        }
    }

    public IdentityKey? GetRelaySigningKey(RelayEndpoint endpoint) =>
        _relaySigningKeys.TryGetValue(endpoint, out var key) ? key : null;

    public void RemoveLink(RelayEndpoint endpoint, PublicIdentityId ownerIdentityId)
    {
        if (_links.TryGetValue(endpoint, out var owners))
        {
            owners.Remove(ownerIdentityId);
        }
    }

    public void SeedTokens(PublicIdentityId ownerIdentityId, PublicIdentityId relayIdentityId, MailboxTokenTriad triad)
    {
        _tokens[(ownerIdentityId, relayIdentityId)] = triad;
    }

    public Task<IReadOnlyList<RelayDirectoryEntry>> ListAsync(CancellationToken ct = default)
    {
        var entries = _links
            .Select(pair => new RelayDirectoryEntry(
                _relayIdentities[pair.Key],
                pair.Key.Value,
                pair.Key,
                IsLocalRelayHost: false,
                pair.Value.ToList(),
                pair.Value.ToList(),
                RelaySigningPublicKey: _relaySigningKeys[pair.Key]))
            .ToList();
        return Task.FromResult<IReadOnlyList<RelayDirectoryEntry>>(entries);
    }

    public Task<DomainResult<RelayDirectoryEntry>> CreateLocalRelayHostAsync(
        string displayName,
        RelayEndpoint endpoint,
        IEnumerable<PublicIdentityId> initialLinkedOwnerIds,
        CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<DomainResult<RelayDirectoryEntry>> RegisterRemoteRelayAsync(
        RelayEndpoint endpoint, IdentityKey relaySigningPublicKey, CertificatePin? pinnedCertificate = null, CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<DomainResult<RelayMailboxBinding>> LinkIdentityAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        DrainToken? drainToken = null,
        CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<DomainResult> UnlinkIdentityAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<DomainResult> SetMailboxBindingStatusAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        RelayBindingStatus status,
        CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<DomainResult<MailboxTokenTriad>> GetMailboxTokensAsync(
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        if (_tokens.TryGetValue((ownerIdentityId, relayIdentityId), out var triad))
        {
            return Task.FromResult(DomainResult<MailboxTokenTriad>.Success(triad));
        }

        return Task.FromResult(DomainResult<MailboxTokenTriad>.Failure(
            new DomainError("MAILBOX_BINDING_NOT_FOUND", "No mailbox binding exists for owner on relay.")));
    }

    public Task<DomainResult> EnsureMailboxProvisionedAsync(
        PublicIdentityId relayIdentityId,
        PublicIdentityId ownerIdentityId,
        DeviceId deviceId,
        CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<DomainResult> ProvisionLinkedMailboxesAsync(
        PublicIdentityId ownerIdentityId,
        CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<DomainResult> UpdateLocalRelayHostEndpointAsync(
        PublicIdentityId relayIdentityId, RelayEndpoint endpoint, CancellationToken ct = default)
        => throw new NotSupportedException();
}

public sealed class InMemoryGroupCredentialsRepository : IGroupCredentialsRepository
{
    private readonly Dictionary<ChannelId, GroupCredentials> _store = [];

    public IReadOnlyCollection<GroupCredentials> All => _store.Values.ToList();

    public Task<GroupCredentials?> GetAsync(ChannelId channelId, CancellationToken cancellationToken = default)
    {
        _store.TryGetValue(channelId, out var value);
        return Task.FromResult(value);
    }

    public Task SaveAsync(GroupCredentials credentials, CancellationToken cancellationToken = default)
    {
        _store[credentials.Id] = credentials;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(ChannelId channelId, CancellationToken cancellationToken = default)
    {
        _store.Remove(channelId);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryRatchetSessionRepository : IRatchetSessionRepository
{
    private readonly Dictionary<(PublicIdentityId, DeviceId, PublicIdentityId, DeviceId, PublicIdentityId), DirectRatchetSessionRecord> _records = [];

    public int SaveCount { get; private set; }

    public Task<DirectRatchetSessionRecord?> GetRecordAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken cancellationToken = default)
    {
        _records.TryGetValue((ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId), out var record);
        return Task.FromResult(record == null ? null : RoundTrip(record));
    }

    public Task SaveRecordAsync(DirectRatchetSessionRecord record, CancellationToken cancellationToken = default)
    {
        SaveCount++;
        _records[(record.OwnerIdentityId, record.OwnerDeviceId, record.RemotePeerId, record.RemoteDeviceId, record.RelayIdentityId)] = record;
        return Task.CompletedTask;
    }

    public Task DeleteRecordAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken cancellationToken = default)
    {
        _records.Remove((ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId));
        return Task.CompletedTask;
    }

    public async Task<bool> HasActiveSessionAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        PublicIdentityId relayIdentityId,
        CancellationToken cancellationToken = default)
    {
        var record = await GetRecordAsync(ownerId, ownerDeviceId, remotePeerId, remoteDeviceId, relayIdentityId, cancellationToken).ConfigureAwait(false);
        return record?.ActiveSession != null;
    }

    private static DirectRatchetSessionRecord RoundTrip(DirectRatchetSessionRecord record)
    {
        var active = record.ActiveSession?.ExportSnapshot();
        var archived = record.ArchivedSessions.Select(s => s.ExportSnapshot()).ToList();

        return DirectRatchetSessionRecord.Rehydrate(
            record.OwnerIdentityId,
            record.OwnerDeviceId,
            record.RemotePeerId,
            record.RemoteDeviceId,
            record.RelayIdentityId,
            active != null ? DirectRatchetSession.Rehydrate(record.OwnerIdentityId, record.OwnerDeviceId, record.RemotePeerId, record.RemoteDeviceId, active) : null,
            archived.Select(s => DirectRatchetSession.Rehydrate(record.OwnerIdentityId, record.OwnerDeviceId, record.RemotePeerId, record.RemoteDeviceId, s)).ToList(),
            record.LastAct,
            record.DirectionChangeCount);
    }
}

public sealed class FakePreKeyBundleProvider : IPreKeyBundleProvider
{
    public int FetchCount { get; private set; }
    public PreKeyBundle? BundleToReturn { get; set; }
    public DomainError? ErrorToReturn { get; set; }

    public Task<DomainResult<PreKeyBundle>> FetchConsumableBundleAsync(
        PublicIdentityId requesterId,
        PublicIdentityId peerId,
        DeviceId? deviceId = null,
        RelayEndpoint? relayEndpoint = null,
        CancellationToken ct = default)
    {
        FetchCount++;
        if (ErrorToReturn.HasValue)
        {
            return Task.FromResult(DomainResult<PreKeyBundle>.Failure(ErrorToReturn.Value));
        }

        return Task.FromResult(DomainResult<PreKeyBundle>.Success(BundleToReturn!));
    }

    public Task<DomainResult<PreKeyBundle>> FetchAuthenticatedAsync(
        PublicIdentityId callerOwnerId,
        RelayEndpoint relayEndpoint,
        PublicIdentityId targetPeerId,
        DeviceId? deviceId = null,
        CancellationToken ct = default)
    {
        FetchCount++;
        if (ErrorToReturn.HasValue)
        {
            return Task.FromResult(DomainResult<PreKeyBundle>.Failure(ErrorToReturn.Value));
        }

        return Task.FromResult(DomainResult<PreKeyBundle>.Success(BundleToReturn!));
    }
}

public sealed class FakeHandshakeInitiator : IHandshakeInitiator
{
    public int InitiateCount { get; private set; }
    public DomainError? ErrorToReturn { get; set; }

    public ValueTask<DomainResult<DirectRatchetSession>> InitiateHandshakeAsync(
        PublicIdentityId ownerId,
        DeviceId ownerDeviceId,
        PublicIdentityId remotePeerId,
        RelayEndpoint relayEndpoint,
        PublicIdentityId relayIdentityId,
        PreKeyBundle remoteBundle,
        AppId? initialAppId = null,
        ReadOnlyMemory<byte>? initialPayload = null,
        ChannelId? groupChannelId = null,
        CancellationToken ct = default)
    {
        InitiateCount++;
        if (ErrorToReturn.HasValue)
        {
            return ValueTask.FromResult(DomainResult<DirectRatchetSession>.Failure(ErrorToReturn.Value));
        }

        return ValueTask.FromResult(DomainResult<DirectRatchetSession>.Success(null!));
    }
}

public sealed class FakeGroupKeyDistributionService : IGroupKeyDistributionService
{
    public int EnsureCallCount { get; private set; }
    public int InvalidateCallCount { get; private set; }
    public ChannelId LastInvalidatedChannelId { get; private set; }

    public ValueTask<DomainResult> EnsureSenderKeyDistributedAsync(
        GroupChannel group,
        PublicIdentityId senderId,
        CancellationToken ct = default)
    {
        EnsureCallCount++;
        return ValueTask.FromResult(DomainResult.Success());
    }

    public ValueTask<DomainResult> InvalidateSenderKeyAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        CancellationToken ct = default)
    {
        InvalidateCallCount++;
        LastInvalidatedChannelId = channelId;
        return ValueTask.FromResult(DomainResult.Success());
    }

    public ValueTask<DomainResult> ProcessInboundDistributionAsync(InboundPayloadContext context, CancellationToken ct = default)
        => ValueTask.FromResult(DomainResult.Success());

    public ValueTask<DomainResult> RedistributeSenderKeyAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        PublicIdentityId requestingPeerId,
        DeviceId requestingDeviceId,
        CancellationToken ct = default)
        => ValueTask.FromResult(DomainResult.Success());
}

public sealed class InMemoryIdentityProfileRepository : Percolator.Domain.Identities.Ports.IIdentityProfileRepository
{
    private readonly List<IdentityProfile> _profiles = [];

    public void Seed(IdentityProfile profile) => _profiles.Add(profile);

    public Task<IdentityProfile?> GetByIdAsync(PublicIdentityId identityId, CancellationToken cancellationToken = default)
        => Task.FromResult(_profiles.FirstOrDefault(p => p.Id == identityId));

    public Task<IReadOnlyList<IdentityProfile>> GetAllAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<IdentityProfile>>(_profiles.ToList());

    public Task SaveAsync(IdentityProfile profile, CancellationToken cancellationToken = default)
    {
        _profiles.RemoveAll(p => p.Id == profile.Id);
        _profiles.Add(profile);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(PublicIdentityId identityId, CancellationToken cancellationToken = default)
    {
        _profiles.RemoveAll(p => p.Id == identityId);
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryGroupStatePersistenceUnit : Percolator.Application.Ports.IGroupStatePersistenceUnit
{
    private readonly Percolator.Domain.Channels.Ports.IChannelRepository _channelRepo;
    private readonly Percolator.Domain.Security.Ports.IGroupCredentialsRepository _credentialsRepo;

    public InMemoryGroupStatePersistenceUnit(
        Percolator.Domain.Channels.Ports.IChannelRepository channelRepo,
        Percolator.Domain.Security.Ports.IGroupCredentialsRepository credentialsRepo)
    {
        _channelRepo = channelRepo;
        _credentialsRepo = credentialsRepo;
    }

    public async Task SaveGroupAndCredentialsAsync(
        Percolator.Domain.Channels.Model.GroupChannel group,
        Percolator.Domain.Security.Model.GroupCredentials credentials,
        CancellationToken ct = default)
    {
        await _channelRepo.SaveGroupAsync(group, ct).ConfigureAwait(false);
        await _credentialsRepo.SaveAsync(credentials, ct).ConfigureAwait(false);
    }
}

internal sealed class NoOpChannelLockService : Percolator.Application.Ports.IChannelLockService
{
    private sealed class NoOpReleaser : IDisposable { public void Dispose() { } }
    public ValueTask<IDisposable> AcquireLockAsync(Percolator.Domain.Channels.ValueObjects.ChannelId channelId, CancellationToken ct = default)
        => ValueTask.FromResult<IDisposable>(new NoOpReleaser());
}
