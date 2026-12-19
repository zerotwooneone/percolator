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
        aci.Value.ToByteArray().CopyTo(bytes.AsSpan(32, 16));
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
        credential.Span[..Math.Min(credential.Length, 32)].CopyTo(bytes);
        serverPublicParams.Span[..Math.Min(serverPublicParams.Length, 32)].CopyTo(bytes.AsSpan(32));
        groupMasterKey.Span.CopyTo(bytes.AsSpan(64, 32));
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

/// <summary>
/// Wire-format-agnostic fake for <see cref="IGroupWireCodec"/>. Uses a trivial symmetric
/// binary encoding (length-prefixed fields, no crypto) so lifecycle tests exercise the
/// service's port interactions without coupling to the infrastructure protobuf format.
/// </summary>
public sealed class FakeGroupWireCodec : IGroupWireCodec
{
    public EncryptedEntriesBlob EncryptRoster(GroupChannel group, BlobKey blobKey, EpochNumber targetEpoch)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(group.Name);
        writer.Write(group.DisappearingMessageTimerSeconds ?? 0u);
        var projected = group.Members.Where(m => m.IsActive || m.IsInvited).ToList();
        writer.Write(projected.Count);
        foreach (var member in projected)
        {
            writer.Write(member.Id.ToByteArray());
            writer.Write((byte)member.Role);
            var status = member.State switch
            {
                MembershipState.Active => RosterMembershipStatus.Active,
                MembershipState.Invited => RosterMembershipStatus.Invited,
                MembershipState.Declined => RosterMembershipStatus.Declined,
                MembershipState.Expired => RosterMembershipStatus.Expired,
                _ => RosterMembershipStatus.Unknown
            };
            writer.Write((byte)status);
            if (member.State is MembershipState.Invited invited)
            {
                writer.Write(true);
                writer.Write(invited.InvitedBy.ToByteArray());
            }
            else
            {
                writer.Write(false);
            }

            if (member.IsActive && member.ProfileCredential is { } cred)
            {
                writer.Write(true);
                writer.Write(cred.ProfileKeySpan);
                writer.Write(cred.IdentityPublicKey.Span);
                writer.Write(cred.ProfileRevision);
                writer.Write(cred.CredentialSignatureSpan);
            }
            else
            {
                writer.Write(false);
            }
        }

        writer.Flush();
        return EncryptedEntriesBlob.FromSpan(stream.ToArray());
    }

    public DomainResult<(string Title, IReadOnlyList<RosterEntry> Entries, uint? DisappearingMessageTimerSeconds)> DecryptRoster(
        EncryptedEntriesBlob blob, BlobKey blobKey, ChannelId channelId, EpochNumber epoch)
    {
        try
        {
            using var stream = new MemoryStream(blob.ToArray());
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            var title = reader.ReadString();
            var encodedTimer = reader.ReadUInt32();
            uint? disappearingMessageTimerSeconds = encodedTimer == 0 ? null : encodedTimer;
            var count = reader.ReadInt32();
            var entries = new List<RosterEntry>();
            for (var i = 0; i < count; i++)
            {
                var memberId = PublicIdentityId.FromBytes(reader.ReadBytes(16));
                var role = (ChannelRole)reader.ReadByte();
                var status = (RosterMembershipStatus)reader.ReadByte();
                PublicIdentityId? invitedBy = reader.ReadBoolean()
                    ? PublicIdentityId.FromBytes(reader.ReadBytes(16))
                    : null;
                GroupMemberProfileCredential? cred = null;
                if (reader.ReadBoolean())
                {
                    var pk = reader.ReadBytes(32);
                    var ik = Percolator.Domain.Identities.ValueObjects.IdentityKey.FromSpan(reader.ReadBytes(32));
                    var rev = reader.ReadUInt32();
                    var sig = reader.ReadBytes(64);
                    if (status == RosterMembershipStatus.Active)
                    {
                        cred = new GroupMemberProfileCredential(pk, ik, rev, sig);
                    }
                }
                entries.Add(new RosterEntry(memberId, role, status, invitedBy, cred));
            }

            return DomainResult<(string, IReadOnlyList<RosterEntry>, uint?)>.Success((title, entries, disappearingMessageTimerSeconds));
        }
        catch (Exception ex)
        {
            return DomainResult<(string, IReadOnlyList<RosterEntry>, uint?)>.Failure(
                new DomainError("ROSTER_DECODE_FAILED", ex.Message));
        }
    }

    public GroupChangeActionsBytes SerializeChangeActions(GroupLedgerMutationKind kind, EpochNumber baseRevision)
    {
        var bytes = new byte[8];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), (int)kind);
        BitConverter.TryWriteBytes(bytes.AsSpan(4, 4), baseRevision.Value);
        return GroupChangeActionsBytes.FromSpan(bytes);
    }

    public DomainResult<GroupChangeActionsDocument> DeserializeChangeActions(GroupChangeActionsBytes actions)
    {
        if (actions.Length < 8)
        {
            return DomainResult<GroupChangeActionsDocument>.Failure(
                new DomainError("ACTIONS_DECODE_FAILED", "Actions document is too short."));
        }

        return DomainResult<GroupChangeActionsDocument>.Success(new GroupChangeActionsDocument(
            (GroupLedgerMutationKind)BitConverter.ToInt32(actions.Span[..4]),
            new EpochNumber(BitConverter.ToUInt32(actions.Span.Slice(4, 4)))));
    }

    // The test relay passes raw actions bytes through as the signed-change payload,
    // so signed-change deserialization is identical to plain actions deserialization.
    public DomainResult<GroupChangeActionsDocument> DeserializeSignedChangeActions(SignedGroupChangeBytes signedChange)
        => DeserializeChangeActions(GroupChangeActionsBytes.FromSpan(signedChange.Span));
}

public sealed class InMemoryAuthCredentialStore : IAuthCredentialStore
{
    private readonly Dictionary<(RelayEndpoint, PublicIdentityId, ulong), CachedAuthCredential> _credentials = [];

    public int GetCount { get; private set; }
    public int SaveCount { get; private set; }

    public Task<CachedAuthCredential?> GetAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        ulong redemptionTimeEpochSeconds,
        CancellationToken ct = default)
    {
        GetCount++;
        _credentials.TryGetValue((endpoint, ownerIdentityId, redemptionTimeEpochSeconds), out var credential);
        return Task.FromResult(credential);
    }

    public Task SaveAsync(
        RelayEndpoint endpoint,
        PublicIdentityId ownerIdentityId,
        CachedAuthCredential credential,
        CancellationToken ct = default)
    {
        SaveCount++;
        _credentials[(endpoint, ownerIdentityId, credential.RedemptionTimeEpochSeconds)] = credential;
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
    private readonly Dictionary<RelayEndpoint, List<PublicIdentityId>> _links = [];
    private readonly Dictionary<(PublicIdentityId Owner, PublicIdentityId Relay), MailboxTokenTriad> _tokens = [];

    public void SeedLink(RelayEndpoint endpoint, PublicIdentityId ownerIdentityId, PublicIdentityId? relayIdentityId = null)
    {
        if (!_relayIdentities.ContainsKey(endpoint))
        {
            _relayIdentities[endpoint] = relayIdentityId ?? PublicIdentityId.New();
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
                pair.Value.ToList()))
            .ToList();
        return Task.FromResult<IReadOnlyList<RelayDirectoryEntry>>(entries);
    }

    public Task<DomainResult<RelayDirectoryEntry>> CreateLocalRelayHostAsync(
        PublicIdentityId relayIdentityId,
        string displayName,
        RelayEndpoint endpoint,
        IEnumerable<PublicIdentityId> initialLinkedOwnerIds,
        CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<DomainResult<RelayDirectoryEntry>> RegisterRemoteRelayAsync(
        PublicIdentityId relayIdentityId,
        RelayEndpoint endpoint,
        CertificatePin? pinnedCertificate = null,
        CancellationToken ct = default)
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
    private readonly Dictionary<(PublicIdentityId, DeviceId, PublicIdentityId, DeviceId), DirectRatchetSession> _sessions = [];

    public int SaveCount { get; private set; }

    public Task<DirectRatchetSession?> GetSessionAsync(
        PublicIdentityId ownerId,
        DeviceId senderDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        CancellationToken cancellationToken = default)
    {
        _sessions.TryGetValue((ownerId, senderDeviceId, remotePeerId, remoteDeviceId), out var session);
        return Task.FromResult(session);
    }

    public Task SaveSessionAsync(DirectRatchetSession session, CancellationToken cancellationToken = default)
    {
        SaveCount++;
        _sessions[(session.OwnerIdentityId, session.OwnerDeviceId, session.RemotePeerId, session.RemoteDeviceId)] = session;
        return Task.CompletedTask;
    }

    public Task DeleteSessionAsync(
        PublicIdentityId ownerId,
        DeviceId senderDeviceId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        CancellationToken cancellationToken = default)
    {
        _sessions.Remove((ownerId, senderDeviceId, remotePeerId, remoteDeviceId));
        return Task.CompletedTask;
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
