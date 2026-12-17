using System.Collections.Concurrent;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Security.Model;
using Percolator.Domain.Security.Ports;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class InMemoryGroupCredentialsRepository : IGroupCredentialsRepository
{
    private readonly ConcurrentDictionary<ChannelId, GroupCredentials> _store = new();

    public Task<GroupCredentials?> GetAsync(ChannelId channelId, CancellationToken ct = default)
        => Task.FromResult(_store.TryGetValue(channelId, out var c) ? c : null);

    public Task SaveAsync(GroupCredentials credentials, CancellationToken ct = default)
    {
        _store[credentials.Id] = credentials;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(ChannelId channelId, CancellationToken ct = default)
    {
        _store.TryRemove(channelId, out _);
        return Task.CompletedTask;
    }
}

public sealed class FakeZkProofEngine : IZkProofEngine
{
    public DomainResult<AuthCredentialBytes> ReceiveAuthCredential(
        AuthCredentialResponseBytes response, PublicIdentityId ownerId, ulong redemptionTimeEpochSeconds, ServerPublicParamsBytes serverPublicParams)
        => DomainResult<AuthCredentialBytes>.Failure(new DomainError("UNSUPPORTED", "Stub"));

    public ZkPresentationBytes PresentAuthCredential(
        AuthCredentialBytes credential, ServerPublicParamsBytes serverPublicParams, GroupMasterKey masterKey)
        => throw new NotSupportedException("Stub");

    public DomainResult<UuidCiphertextBytes> EncryptUuid(PublicIdentityId identityId, GroupMasterKey masterKey)
        => DomainResult<UuidCiphertextBytes>.Failure(new DomainError("UNSUPPORTED", "Stub"));

    public DomainResult<PublicIdentityId> DecryptUuid(UuidCiphertextBytes ciphertext, GroupMasterKey masterKey)
        => DomainResult<PublicIdentityId>.Failure(new DomainError("UNSUPPORTED", "Stub"));

    public DomainResult<IReadOnlyList<GroupSendEndorsementBytes>> ReceiveGroupSendEndorsements(
        GroupSendEndorsementsResponseBytes response, IReadOnlyList<PublicIdentityId> activeMemberIds, DateTimeOffset nowUtc, GroupMasterKey masterKey, ServerPublicParamsBytes serverPublicParams)
        => DomainResult<IReadOnlyList<GroupSendEndorsementBytes>>.Failure(new DomainError("UNSUPPORTED", "Stub"));

    public DomainResult<ulong> GetGroupSendEndorsementsExpiration(GroupSendEndorsementsResponseBytes response)
        => DomainResult<ulong>.Failure(new DomainError("UNSUPPORTED", "Stub"));

    public DomainResult<GroupSendEndorsementBytes> CombineGroupSendEndorsements(IReadOnlyList<GroupSendEndorsementBytes> endorsements)
        => DomainResult<GroupSendEndorsementBytes>.Failure(new DomainError("UNSUPPORTED", "Stub"));

    public DomainResult<GroupSendEndorsementBytes> RemoveGroupSendEndorsement(
        GroupSendEndorsementBytes combined, GroupSendEndorsementBytes toRemove)
        => DomainResult<GroupSendEndorsementBytes>.Failure(new DomainError("UNSUPPORTED", "Stub"));

    public DomainResult<GroupSendFullTokenBytes> CreateGroupSendFullToken(
        GroupSendEndorsementBytes endorsement, GroupMasterKey masterKey, ulong expirationEpochSeconds)
        => DomainResult<GroupSendFullTokenBytes>.Failure(new DomainError("UNSUPPORTED", "Stub"));
}
