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
/// The relay persists only the opaque encrypted roster blob, the current epoch, the group
/// public parameters, and the encrypted-UUID role sets (<see cref="UuidCiphertextBytes"/> —
/// zero plaintext identities). No routing tokens are stored: fan-out targets are provided
/// transiently by the sender per dispatch (session-flow §8.3). Authorization is enforced by
/// verifying the presenter's zkgroup <c>AuthCredentialWithPniPresentation</c> through the
/// <see cref="IZkGroupVerifier"/> port and checking the verified presenter ciphertext against
/// the encrypted-UUID role sets.
/// </summary>
public sealed class RelayGroupLedger : AggregateRoot<ChannelId>
{
    public override ChannelId Id => ChannelId;
    public ChannelId ChannelId { get; }
    public PublicIdentityId RelayIdentityId { get; }
    public EpochNumber CurrentEpoch { get; private set; }
    public EncryptedEntriesBlob EncryptedRosterBlob { get; private set; }
    public ZkGroupPublicParams PublicParams { get; }
    public IReadOnlySet<UuidCiphertextBytes> AdminUuidCiphertexts { get; private set; }
    public IReadOnlySet<UuidCiphertextBytes> ActiveUuidCiphertexts { get; private set; }
    public IReadOnlySet<UuidCiphertextBytes> PendingUuidCiphertexts { get; private set; }
    public DateTimeOffset LastUpdatedUtc { get; private set; }

    private RelayGroupLedger(
        ChannelId channelId,
        PublicIdentityId relayIdentityId,
        EpochNumber initialEpoch,
        EncryptedEntriesBlob initialBlob,
        ZkGroupPublicParams publicParams,
        IReadOnlySet<UuidCiphertextBytes> adminUuidCiphertexts,
        IReadOnlySet<UuidCiphertextBytes> activeUuidCiphertexts,
        IReadOnlySet<UuidCiphertextBytes> pendingUuidCiphertexts,
        DateTimeOffset createdAtUtc)
    {
        ChannelId = channelId;
        RelayIdentityId = relayIdentityId;
        CurrentEpoch = initialEpoch;
        EncryptedRosterBlob = initialBlob;
        PublicParams = publicParams;
        AdminUuidCiphertexts = adminUuidCiphertexts;
        ActiveUuidCiphertexts = activeUuidCiphertexts;
        PendingUuidCiphertexts = pendingUuidCiphertexts;
        LastUpdatedUtc = createdAtUtc;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static RelayGroupLedger Rehydrate(
        ChannelId channelId,
        PublicIdentityId relayIdentityId,
        EpochNumber epoch,
        EncryptedEntriesBlob rosterBlob,
        ZkGroupPublicParams publicParams,
        IReadOnlySet<UuidCiphertextBytes> adminUuidCiphertexts,
        IReadOnlySet<UuidCiphertextBytes> activeUuidCiphertexts,
        IReadOnlySet<UuidCiphertextBytes> pendingUuidCiphertexts,
        DateTimeOffset lastUpdatedUtc)
    {
        if (!channelId.IsValid) throw new ArgumentException("ChannelId cannot be empty.", nameof(channelId));
        if (!relayIdentityId.IsValid) throw new ArgumentException("RelayIdentityId cannot be empty.", nameof(relayIdentityId));
        ArgumentNullException.ThrowIfNull(rosterBlob);
        ArgumentNullException.ThrowIfNull(publicParams);
        ArgumentNullException.ThrowIfNull(adminUuidCiphertexts);
        ArgumentNullException.ThrowIfNull(activeUuidCiphertexts);
        ArgumentNullException.ThrowIfNull(pendingUuidCiphertexts);

        if (rosterBlob.Length == 0)
        {
            throw new ArgumentException("Encrypted roster blob cannot be empty.", nameof(rosterBlob));
        }

        return new RelayGroupLedger(
            channelId,
            relayIdentityId,
            epoch,
            rosterBlob,
            publicParams,
            adminUuidCiphertexts,
            activeUuidCiphertexts,
            pendingUuidCiphertexts,
            lastUpdatedUtc);
    }

    /// <summary>
    /// Creates the genesis ledger for a new group. The creator's presentation is verified and
    /// the verified creator ciphertext must appear in both the admin and active sets, preventing
    /// unauthenticated group-creation spam and guaranteeing the creator is in the initial admin set.
    /// </summary>
    public static DomainResult<RelayGroupLedger> CreateGenesis(
        ChannelId channelId,
        PublicIdentityId relayIdentityId,
        EncryptedEntriesBlob genesisBlob,
        ZkGroupPublicParams publicParams,
        IReadOnlySet<UuidCiphertextBytes> adminUuidCiphertexts,
        IReadOnlySet<UuidCiphertextBytes> activeUuidCiphertexts,
        IReadOnlySet<UuidCiphertextBytes> pendingUuidCiphertexts,
        ZkPresentationBytes creatorPresentation,
        ServerSecretParamsBytes serverSecretParams,
        IZkGroupVerifier zkVerifier,
        IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(zkVerifier);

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

        if (adminUuidCiphertexts == null || adminUuidCiphertexts.Count == 0)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError("EMPTY_ADMIN_SET", "Genesis admin set cannot be empty."));
        }

        ArgumentNullException.ThrowIfNull(activeUuidCiphertexts);
        ArgumentNullException.ThrowIfNull(pendingUuidCiphertexts);

        if (creatorPresentation == null)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError("INVALID_ZK_PROOF", "Creator ZK presentation cannot be null."));
        }

        var verification = zkVerifier.VerifyPresentation(creatorPresentation, serverSecretParams, publicParams, timeProvider.UtcNow);
        if (verification.IsFailure)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError("INVALID_ZK_PROOF", "The creator ZK presentation is invalid for group genesis."));
        }

        var creatorAciCiphertext = verification.Value;
        if (!adminUuidCiphertexts.Contains(creatorAciCiphertext) || !activeUuidCiphertexts.Contains(creatorAciCiphertext))
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError(
                "CREATOR_NOT_IN_ROLE_SETS",
                "The verified creator ciphertext must appear in both the genesis admin and active sets."));
        }

        if (!adminUuidCiphertexts.All(activeUuidCiphertexts.Contains))
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError("ADMIN_NOT_ACTIVE", "Every admin ciphertext must also be present in the active member set."));
        }

        var ledger = new RelayGroupLedger(
            channelId,
            relayIdentityId,
            EpochNumber.Genesis,
            genesisBlob,
            publicParams,
            new HashSet<UuidCiphertextBytes>(adminUuidCiphertexts),
            new HashSet<UuidCiphertextBytes>(activeUuidCiphertexts),
            new HashSet<UuidCiphertextBytes>(pendingUuidCiphertexts),
            timeProvider.UtcNow);

        return DomainResult<RelayGroupLedger>.Success(ledger);
    }

    /// <summary>
    /// Atomically commits a roster mutation after verifying the presenter's zkgroup presentation
    /// and enforcing role authorization against the encrypted-UUID role sets:
    /// <list type="bullet">
    /// <item><c>PromotePending</c>: the ledger itself moves the presenter ciphertext from
    /// <c>PendingUuidCiphertexts</c> to <c>ActiveUuidCiphertexts</c> (caller-supplied role sets are
    /// ignored so a pending invitee cannot elevate themselves to admin or touch other members).</item>
    /// <item><c>DeletePending</c>: the ledger itself removes the presenter ciphertext from
    /// <c>PendingUuidCiphertexts</c> (leaving admin and active untouched).</item>
    /// <item>Admin mutations (<c>AddPending</c>, <c>DeleteMember</c>, <c>ModifyTitle</c>): require the
    /// presenter in <c>AdminUuidCiphertexts</c> and accept the admin-supplied replacement role sets,
    /// enforcing a non-empty admin set.</item>
    /// </list>
    /// Mutations are replay-protected by the monotonic <c>baseEpoch == CurrentEpoch</c> check.
    /// </summary>
    public DomainResult CommitMutation(
        EpochNumber baseEpoch,
        GroupLedgerMutationKind mutationKind,
        EncryptedEntriesBlob newRosterBlob,
        ZkPresentationBytes presentation,
        ServerSecretParamsBytes serverSecretParams,
        IZkGroupVerifier zkVerifier,
        IDateTimeProvider timeProvider,
        IReadOnlySet<UuidCiphertextBytes>? newAdminUuidCiphertexts = null,
        IReadOnlySet<UuidCiphertextBytes>? newActiveUuidCiphertexts = null,
        IReadOnlySet<UuidCiphertextBytes>? newPendingUuidCiphertexts = null)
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
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "ZK presentation cannot be null."));
        }

        var verification = zkVerifier.VerifyPresentation(presentation, serverSecretParams, PublicParams, timeProvider.UtcNow);
        if (verification.IsFailure)
        {
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "The ZK presentation is invalid for this mutation."));
        }

        var presenterAciCiphertext = verification.Value;

        IReadOnlySet<UuidCiphertextBytes> nextAdmin;
        IReadOnlySet<UuidCiphertextBytes> nextActive;
        IReadOnlySet<UuidCiphertextBytes> nextPending;

        switch (mutationKind)
        {
            case GroupLedgerMutationKind.PromotePending:
                if (!PendingUuidCiphertexts.Contains(presenterAciCiphertext))
                {
                    return DomainResult.Failure(new DomainError("UNAUTHORIZED_MUTATION", "Only a pending member of this group may promote themselves."));
                }

                var promotedActive = new HashSet<UuidCiphertextBytes>(ActiveUuidCiphertexts) { presenterAciCiphertext };
                var promotedPending = new HashSet<UuidCiphertextBytes>(PendingUuidCiphertexts);
                promotedPending.Remove(presenterAciCiphertext);

                nextAdmin = AdminUuidCiphertexts;
                nextActive = promotedActive;
                nextPending = promotedPending;
                break;

            case GroupLedgerMutationKind.DeletePending:
                if (!PendingUuidCiphertexts.Contains(presenterAciCiphertext))
                {
                    return DomainResult.Failure(new DomainError("UNAUTHORIZED_MUTATION", "Only a pending member of this group may withdraw themselves."));
                }

                var withdrawnPending = new HashSet<UuidCiphertextBytes>(PendingUuidCiphertexts);
                withdrawnPending.Remove(presenterAciCiphertext);

                nextAdmin = AdminUuidCiphertexts;
                nextActive = ActiveUuidCiphertexts;
                nextPending = withdrawnPending;
                break;

            case GroupLedgerMutationKind.AddPending:
            case GroupLedgerMutationKind.DeleteMember:
            case GroupLedgerMutationKind.ModifyTitle:
            case GroupLedgerMutationKind.ModifyTimer:
            case GroupLedgerMutationKind.ModifyRole:
                if (!AdminUuidCiphertexts.Contains(presenterAciCiphertext))
                {
                    return DomainResult.Failure(new DomainError("UNAUTHORIZED_MUTATION", "Only an admin of this group may commit this mutation."));
                }

                if (newAdminUuidCiphertexts == null || newActiveUuidCiphertexts == null || newPendingUuidCiphertexts == null)
                {
                    return DomainResult.Failure(new DomainError("MISSING_ROLE_SETS", "Admin mutations must supply the replacement admin, active, and pending role sets."));
                }

                if (newAdminUuidCiphertexts.Count == 0)
                {
                    return DomainResult.Failure(new DomainError("EMPTY_ADMIN_SET", "The replacement admin set cannot be empty."));
                }

                if (!newAdminUuidCiphertexts.All(newActiveUuidCiphertexts.Contains))
                {
                    return DomainResult.Failure(new DomainError("ADMIN_NOT_ACTIVE", "Every admin ciphertext must also be present in the active member set."));
                }

                nextAdmin = new HashSet<UuidCiphertextBytes>(newAdminUuidCiphertexts);
                nextActive = new HashSet<UuidCiphertextBytes>(newActiveUuidCiphertexts);
                nextPending = new HashSet<UuidCiphertextBytes>(newPendingUuidCiphertexts);
                break;

            case GroupLedgerMutationKind.ModifyMemberProfile:
                if (!ActiveUuidCiphertexts.Contains(presenterAciCiphertext))
                {
                    return DomainResult.Failure(new DomainError("UNAUTHORIZED_MUTATION", "Only an active member of this group may update their member profile."));
                }

                nextAdmin = AdminUuidCiphertexts;
                nextActive = ActiveUuidCiphertexts;
                nextPending = PendingUuidCiphertexts;
                break;

            default:
                return DomainResult.Failure(new DomainError("UNKNOWN_MUTATION_KIND", $"Unsupported mutation kind '{mutationKind}'."));
        }

        EncryptedRosterBlob = newRosterBlob;
        AdminUuidCiphertexts = nextAdmin;
        ActiveUuidCiphertexts = nextActive;
        PendingUuidCiphertexts = nextPending;

        CurrentEpoch = CurrentEpoch.Next();
        LastUpdatedUtc = timeProvider.UtcNow;

        AddDomainEvent(new EpochCommittedEvent(ChannelId, CurrentEpoch, LastUpdatedUtc));

        return DomainResult.Success();
    }

    /// <summary>
    /// Verifies the presenter is authorized to dispatch group messages: the verified presenter
    /// ciphertext must be in <c>ActiveUuidCiphertexts</c>. Group message replay protection is
    /// enforced client-side by Sender Key counters, not by this ledger.
    /// </summary>
    public DomainResult VerifyDispatchAccess(
        ZkPresentationBytes presentation,
        ServerSecretParamsBytes serverSecretParams,
        IZkGroupVerifier zkVerifier,
        IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(zkVerifier);
        if (presentation == null)
        {
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "ZK presentation cannot be null."));
        }

        var verification = zkVerifier.VerifyPresentation(presentation, serverSecretParams, PublicParams, timeProvider.UtcNow);
        if (verification.IsFailure)
        {
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "The ZK presentation is invalid for group message dispatch."));
        }

        if (!ActiveUuidCiphertexts.Contains(verification.Value))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_DISPATCH", "Only an active member of this group may dispatch messages."));
        }

        return DomainResult.Success();
    }

    /// <summary>
    /// Verifies the presenter is authorized to read group state: the verified presenter ciphertext
    /// must be in <c>ActiveUuidCiphertexts</c> or <c>PendingUuidCiphertexts</c> (pending members may
    /// read so they can decide whether to accept the invitation).
    /// </summary>
    public DomainResult VerifyReadAccess(
        ZkPresentationBytes presentation,
        ServerSecretParamsBytes serverSecretParams,
        IZkGroupVerifier zkVerifier,
        IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(zkVerifier);
        if (presentation == null)
        {
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "ZK presentation cannot be null."));
        }

        var verification = zkVerifier.VerifyPresentation(presentation, serverSecretParams, PublicParams, timeProvider.UtcNow);
        if (verification.IsFailure)
        {
            return DomainResult.Failure(new DomainError("INVALID_ZK_PROOF", "The ZK presentation is invalid for group state read."));
        }

        var presenterAciCiphertext = verification.Value;
        if (!ActiveUuidCiphertexts.Contains(presenterAciCiphertext) && !PendingUuidCiphertexts.Contains(presenterAciCiphertext))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_READ", "Only an active or pending member of this group may read group state."));
        }

        return DomainResult.Success();
    }
}
