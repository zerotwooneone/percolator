using System.Buffers.Binary;
using System.Security.Cryptography;
using System.ComponentModel;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Events;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.Hosting;

/// <summary>
/// Blind relay-side ledger for a group channel, aligned with Signal's Private Group System.
/// The relay persists only the opaque encrypted roster blob, the current epoch, and the group
/// public parameters. No routing tokens are stored: fan-out targets are provided transiently
/// by the sender per dispatch (session-flow §8.3). Roster mutations are authorized through
/// the <see cref="IZkGroupVerifier"/> port against the current encrypted roster.
/// </summary>
public sealed class RelayGroupLedger : AggregateRoot<ChannelId>
{
    public const int MaxTrackedDispatches = 1024;

    public override ChannelId Id => ChannelId;
    public ChannelId ChannelId { get; }
    public PublicIdentityId RelayIdentityId { get; }
    public EpochNumber CurrentEpoch { get; private set; }
    public EncryptedEntriesBlob EncryptedRosterBlob { get; private set; }
    public ZkGroupPublicParams PublicParams { get; }
    public DateTimeOffset LastUpdatedUtc { get; private set; }

    private readonly HashSet<Guid> _recentDispatchDigests = [];
    private readonly Queue<Guid> _recentDispatchOrder = new();

    private RelayGroupLedger(
        ChannelId channelId,
        PublicIdentityId relayIdentityId,
        EpochNumber initialEpoch,
        EncryptedEntriesBlob initialBlob,
        ZkGroupPublicParams publicParams,
        DateTimeOffset createdAtUtc)
    {
        ChannelId = channelId;
        RelayIdentityId = relayIdentityId;
        CurrentEpoch = initialEpoch;
        EncryptedRosterBlob = initialBlob;
        PublicParams = publicParams;
        LastUpdatedUtc = createdAtUtc;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static RelayGroupLedger Rehydrate(
        ChannelId channelId,
        PublicIdentityId relayIdentityId,
        EpochNumber epoch,
        EncryptedEntriesBlob rosterBlob,
        ZkGroupPublicParams publicParams,
        DateTimeOffset lastUpdatedUtc)
    {
        if (!channelId.IsValid) throw new ArgumentException("ChannelId cannot be empty.", nameof(channelId));
        if (!relayIdentityId.IsValid) throw new ArgumentException("RelayIdentityId cannot be empty.", nameof(relayIdentityId));
        ArgumentNullException.ThrowIfNull(rosterBlob);
        ArgumentNullException.ThrowIfNull(publicParams);

        if (rosterBlob.Length == 0)
        {
            throw new ArgumentException("Encrypted roster blob cannot be empty.", nameof(rosterBlob));
        }

        return new RelayGroupLedger(channelId, relayIdentityId, epoch, rosterBlob, publicParams, lastUpdatedUtc);
    }

    public static DomainResult<RelayGroupLedger> CreateGenesis(
        ChannelId channelId,
        PublicIdentityId relayIdentityId,
        EncryptedEntriesBlob genesisBlob,
        ZkGroupPublicParams publicParams,
        IDateTimeProvider timeProvider)
    {
        if (!channelId.IsValid)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError("INVALID_CHANNEL_ID", "ChannelId cannot be empty."));
        }

        if (genesisBlob == null || genesisBlob.Length == 0)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError("EMPTY_ROSTER", "Group genesis roster blob cannot be empty."));
        }

        if (publicParams == null || publicParams.Length == 0)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError("INVALID_PUBLIC_PARAMS", "Group public parameters cannot be empty."));
        }

        var ledger = new RelayGroupLedger(
            channelId,
            relayIdentityId,
            EpochNumber.Genesis,
            genesisBlob,
            publicParams,
            timeProvider.UtcNow);

        return DomainResult<RelayGroupLedger>.Success(ledger);
    }

    /// <summary>
    /// Atomically commits a roster mutation after verifying the presenter's zero-knowledge proof
    /// against the current encrypted roster. The mutation kind determines the required proof class:
    /// active-admin proofs for AddPending/DeleteMember/ModifyTitle, pending-member self-proofs
    /// for PromotePending/DeletePending.
    /// </summary>
    public DomainResult CommitMutation(
        EpochNumber baseEpoch,
        GroupLedgerMutationKind mutationKind,
        EncryptedEntriesBlob newRosterBlob,
        ZkPresentationBytes presentation,
        IZkGroupVerifier zkVerifier,
        IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(zkVerifier);

        if (baseEpoch != CurrentEpoch)
        {
            return DomainResult.Failure(new DomainError("EPOCH_CONFLICT", $"Base epoch {baseEpoch.Value} does not match ledger current epoch {CurrentEpoch.Value}. Rebase required."));
        }

        if (newRosterBlob == null || newRosterBlob.Length == 0)
        {
            return DomainResult.Failure(new DomainError("EMPTY_ROSTER", "Group mutation roster blob cannot be empty."));
        }

        if (presentation == null)
        {
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "ZK presentation proof cannot be null."));
        }

        Span<byte> transcriptChallenge = stackalloc byte[32];
        ComputeMutationChallenge(newRosterBlob, mutationKind, transcriptChallenge);

        if (!zkVerifier.VerifyMutationPresentation(CurrentEpoch, presentation, transcriptChallenge, PublicParams, EncryptedRosterBlob, mutationKind))
        {
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "The ZK membership presentation proof is invalid for this mutation."));
        }

        EncryptedRosterBlob = newRosterBlob;

        _recentDispatchDigests.Clear();
        _recentDispatchOrder.Clear();

        CurrentEpoch = CurrentEpoch.Next();
        LastUpdatedUtc = timeProvider.UtcNow;

        AddDomainEvent(new EpochCommittedEvent(ChannelId, CurrentEpoch, LastUpdatedUtc));

        return DomainResult.Success();
    }

    public DomainResult VerifyDispatch(
        ZkPresentationBytes proof,
        ReadOnlySpan<byte> envelopeCiphertext,
        IZkGroupVerifier zkVerifier)
    {
        if (proof == null)
        {
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "ZK presentation proof cannot be null."));
        }

        if (envelopeCiphertext.IsEmpty)
        {
            return DomainResult.Failure(new DomainError("EMPTY_CIPHERTEXT", "Group dispatch ciphertext cannot be empty."));
        }

        Span<byte> challengeHash = stackalloc byte[32];
        ComputeDispatchChallenge(envelopeCiphertext, challengeHash);

        var replayDigest = ComputeDispatchReplayDigest(CurrentEpoch.Value, challengeHash, proof.Span);
        if (_recentDispatchDigests.Contains(replayDigest))
        {
            return DomainResult.Failure(new DomainError(
                "DISPATCH_REPLAY_DETECTED",
                "Duplicate group dispatch envelope and ZK proof detected."));
        }

        if (!zkVerifier.VerifyMemberPresentation(CurrentEpoch, proof, challengeHash, PublicParams))
        {
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "The ZK membership presentation proof is invalid for group message dispatch."));
        }

        RecordDispatchDigest(replayDigest);
        return DomainResult.Success();
    }

    public DomainResult VerifyReadPresentation(ZkPresentationBytes proof, IZkGroupVerifier zkVerifier)
    {
        ArgumentNullException.ThrowIfNull(zkVerifier);
        if (proof == null)
        {
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "ZK presentation proof cannot be null."));
        }

        Span<byte> challenge = stackalloc byte[32];
        ComputeReadChallenge(ChannelId, CurrentEpoch, challenge);
        if (!zkVerifier.VerifyMemberPresentation(CurrentEpoch, proof, challenge, PublicParams))
        {
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "The ZK membership presentation proof is invalid for group state read."));
        }

        return DomainResult.Success();
    }

    public static void ComputeReadChallenge(
        ChannelId channelId,
        EpochNumber epoch,
        Span<byte> destination)
    {
        Span<byte> buffer = stackalloc byte[20];
        channelId.TryWriteBytes(buffer[..16]);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer[16..20], epoch.Value);
        SHA256.HashData(buffer, destination);
    }

    public static void ComputeDispatchChallenge(
        ReadOnlySpan<byte> envelopeCiphertext,
        Span<byte> destination)
    {
        SHA256.HashData(envelopeCiphertext, destination);
    }

    public static void ComputeMutationChallenge(
        EncryptedEntriesBlob newRosterBlob,
        GroupLedgerMutationKind mutationKind,
        Span<byte> destination)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(newRosterBlob.Span);
        sha.AppendData([(byte)mutationKind]);
        sha.GetHashAndReset(destination);
    }

    private Guid ComputeDispatchReplayDigest(
        uint epoch,
        ReadOnlySpan<byte> challengeHash,
        ReadOnlySpan<byte> proofBytes)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> header = stackalloc byte[20];
        ChannelId.TryWriteBytes(header[..16]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..20], epoch);
        sha.AppendData(header);
        sha.AppendData(challengeHash);
        sha.AppendData(proofBytes);

        Span<byte> fullHash = stackalloc byte[32];
        sha.GetHashAndReset(fullHash);
        return new Guid(fullHash[..16]);
    }

    private void RecordDispatchDigest(Guid digest)
    {
        while (_recentDispatchDigests.Count >= MaxTrackedDispatches && _recentDispatchOrder.TryDequeue(out var oldest))
        {
            _recentDispatchDigests.Remove(oldest);
        }

        if (_recentDispatchDigests.Add(digest))
        {
            _recentDispatchOrder.Enqueue(digest);
        }
    }
}
