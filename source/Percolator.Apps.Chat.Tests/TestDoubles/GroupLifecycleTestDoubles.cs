using Percolator.Application.Ingress;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.Model;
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

    public AuthCredentialMacBytes DeriveAuthCredentialMac(GroupMasterKey masterKey, PublicIdentityId memberIdentityId)
    {
        var bytes = new byte[32];
        masterKey.Span.CopyTo(bytes.AsSpan(0, 32));
        bytes[0] ^= memberIdentityId.Value.ToByteArray()[0];
        return AuthCredentialMacBytes.FromSpan(bytes);
    }
}

public sealed class FakeZkProofEngine : IZkProofEngine
{
    public bool VerifyGroupPresentation(
        uint epoch,
        ZkPresentationBytes presentation,
        ReadOnlySpan<byte> transcriptChallenge,
        ZkGroupPublicParams publicParams) => true;

    public ZkPresentationBytes GenerateGroupPresentation(
        uint epoch,
        ReadOnlySpan<byte> transcriptChallenge,
        ReadOnlySpan<byte> groupMasterSecret32,
        ReadOnlySpan<byte> authCredentialMac)
    {
        var bytes = new byte[64];
        transcriptChallenge.CopyTo(bytes.AsSpan(0, 32));
        return ZkPresentationBytes.FromSpan(bytes);
    }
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
    private readonly Dictionary<(PublicIdentityId, PublicIdentityId, DeviceId), DirectRatchetSession> _sessions = [];

    public int SaveCount { get; private set; }

    public Task<DirectRatchetSession?> GetSessionAsync(
        PublicIdentityId ownerId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        CancellationToken cancellationToken = default)
    {
        _sessions.TryGetValue((ownerId, remotePeerId, remoteDeviceId), out var session);
        return Task.FromResult(session);
    }

    public Task SaveSessionAsync(DirectRatchetSession session, CancellationToken cancellationToken = default)
    {
        SaveCount++;
        _sessions[(session.OwnerIdentityId, session.RemotePeerId, session.RemoteDeviceId)] = session;
        return Task.CompletedTask;
    }

    public Task DeleteSessionAsync(
        PublicIdentityId ownerId,
        PublicIdentityId remotePeerId,
        DeviceId remoteDeviceId,
        CancellationToken cancellationToken = default)
    {
        _sessions.Remove((ownerId, remotePeerId, remoteDeviceId));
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
        BlindedRoutingToken targetRoutingToken,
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

public sealed class FakeHandshakeService : IHandshakeService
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
        CancellationToken ct = default)
    {
        InitiateCount++;
        if (ErrorToReturn.HasValue)
        {
            return ValueTask.FromResult(DomainResult<DirectRatchetSession>.Failure(ErrorToReturn.Value));
        }

        return ValueTask.FromResult(DomainResult<DirectRatchetSession>.Success(null!));
    }

    public ValueTask<DomainResult> ReceiveInvitationAsync(InboundHandshakeEnvelope envelope, CancellationToken ct = default)
        => ValueTask.FromResult(DomainResult.Success());

    public ValueTask<DomainResult> CompletePendingHandshakeAsync(
        PublicIdentityId recipientId,
        PublicIdentityId senderId,
        CancellationToken ct = default)
        => ValueTask.FromResult(DomainResult.Success());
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
