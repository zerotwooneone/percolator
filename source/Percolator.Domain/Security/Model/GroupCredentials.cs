namespace Percolator.Domain.Security.Model;

using System;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Aggregate root representing the client-side cryptographic credentials for a group channel.
/// Manages the group master key, authentication credential MAC, current epoch, and derived blob key under memory zeroization guarantees.
/// </summary>
public sealed class GroupCredentials : AggregateRoot<ChannelId>, ISensitiveSecret
{
    public override ChannelId Id { get; }
    public GroupMasterKey MasterKey { get; private set; }
    public ZkGroupPublicParams PublicParams { get; }
    public AuthCredentialMacBytes AuthCredentialMac { get; private set; }
    public EpochNumber CurrentEpoch { get; private set; }
    public BlobKey? LocalBlobKey { get; private set; }
    public bool IsZeroized { get; private set; }

    public GroupCredentials(
        ChannelId channelId,
        GroupMasterKey masterKey,
        ZkGroupPublicParams publicParams,
        AuthCredentialMacBytes authCredentialMac,
        BlobKey? localBlobKey = null,
        EpochNumber currentEpoch = default)
    {
        Id = channelId;
        MasterKey = masterKey ?? throw new ArgumentNullException(nameof(masterKey));
        PublicParams = publicParams ?? throw new ArgumentNullException(nameof(publicParams));
        AuthCredentialMac = authCredentialMac ?? throw new ArgumentNullException(nameof(authCredentialMac));
        LocalBlobKey = localBlobKey;
        CurrentEpoch = currentEpoch.Value == 0 ? EpochNumber.Genesis : currentEpoch;
    }

    public static DomainResult<GroupCredentials> CreateGenesis(
        ChannelId channelId,
        GroupMasterKey masterKey,
        ZkGroupPublicParams publicParams,
        AuthCredentialMacBytes authCredentialMac,
        BlobKey? localBlobKey = null)
    {
        if (masterKey == null)
        {
            return DomainResult<GroupCredentials>.Failure(new DomainError(
                "INVALID_MASTER_KEY", "Group master key cannot be null."));
        }

        if (publicParams == null || publicParams.Length == 0)
        {
            return DomainResult<GroupCredentials>.Failure(new DomainError(
                "INVALID_PUBLIC_PARAMS", "Group public parameters cannot be empty."));
        }

        if (authCredentialMac == null || authCredentialMac.Span.IsEmpty)
        {
            return DomainResult<GroupCredentials>.Failure(new DomainError(
                "INVALID_AUTH_MAC", "Auth credential MAC cannot be empty."));
        }

        var credentials = new GroupCredentials(channelId, masterKey, publicParams, authCredentialMac, localBlobKey, EpochNumber.Genesis);
        return DomainResult<GroupCredentials>.Success(credentials);
    }

    public DomainResult UpdateEpoch(EpochNumber newEpoch)
    {
        if (newEpoch.Value < CurrentEpoch.Value)
        {
            return DomainResult.Failure(new DomainError(
                "EPOCH_ROLLBACK_PROHIBITED",
                $"Cannot regress epoch from {CurrentEpoch.Value} to {newEpoch.Value}."));
        }

        CurrentEpoch = newEpoch;
        return DomainResult.Success();
    }

    public void UpdateAuthCredentialMac(AuthCredentialMacBytes newAuthCredentialMac)
    {
        ArgumentNullException.ThrowIfNull(newAuthCredentialMac);
        AuthCredentialMac = newAuthCredentialMac;
    }

    public void SetBlobKey(BlobKey blobKey)
    {
        ArgumentNullException.ThrowIfNull(blobKey);
        LocalBlobKey?.Dispose();
        LocalBlobKey = blobKey;
    }

    public void Zeroize()
    {
        if (IsZeroized) return;
        MasterKey?.Dispose();
        LocalBlobKey?.Dispose();
        IsZeroized = true;
    }

    public void Dispose()
    {
        Zeroize();
    }
}
