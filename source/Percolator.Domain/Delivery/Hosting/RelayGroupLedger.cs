using System.ComponentModel;
using Percolator.Domain.Channels.Model;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Events;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Delivery.Hosting;

/// <summary>
/// Blind relay-side ledger for a group channel, aligned with Signal's Private Group System (Groups V2).
/// The relay persists structured encrypted fields (<see cref="EncryptedTitle"/>,
/// <see cref="EncryptedDisappearingTimer"/>), per-member records keyed by deterministic 65-byte
/// <see cref="UuidCiphertextBytes"/>, the current epoch, and the group public parameters — zero
/// plaintext identities, zero routing tables. Authorization is enforced by verifying the presenter's
/// zkgroup <c>AuthCredentialWithPniPresentation</c> through <see cref="IZkGroupVerifier"/> and
/// applying only the authorized <see cref="RelayMutationDelta"/>.
/// </summary>
public sealed class RelayGroupLedger : AggregateRoot<ChannelId>
{
    private readonly Dictionary<UuidCiphertextBytes, RelayMemberEntry> _activeMembers;
    private readonly Dictionary<UuidCiphertextBytes, RelayPendingMemberEntry> _pendingMembers;

    public override ChannelId Id => ChannelId;
    public ChannelId ChannelId { get; }
    public PublicIdentityId RelayIdentityId { get; }
    public EpochNumber CurrentEpoch { get; private set; }
    public EncryptedFieldBytes EncryptedTitle { get; private set; }
    public EncryptedFieldBytes EncryptedDisappearingTimer { get; private set; }

    /// <summary>
    /// Opaque blob-key-encrypted group avatar reference (Signal GV2 group profile);
    /// <c>null</c> means no custom avatar — clients fall back to a deterministic identicon.
    /// </summary>
    public EncryptedFieldBytes? EncryptedAvatar { get; private set; }

    /// <summary>
    /// Opaque blob-key-encrypted group description (Signal GV2 group profile);
    /// <c>null</c> means no description is set.
    /// </summary>
    public EncryptedFieldBytes? EncryptedDescription { get; private set; }
    public ZkGroupPublicParams PublicParams { get; }
    public IReadOnlyDictionary<UuidCiphertextBytes, RelayMemberEntry> ActiveMembers => _activeMembers;
    public IReadOnlyDictionary<UuidCiphertextBytes, RelayPendingMemberEntry> PendingMembers => _pendingMembers;
    public DateTimeOffset LastUpdatedUtc { get; private set; }

    public IReadOnlySet<UuidCiphertextBytes> AdminUuidCiphertexts =>
        _activeMembers.Values.Where(m => m.Role == ChannelRole.Admin).Select(m => m.UuidCiphertext).ToHashSet();

    public IReadOnlySet<UuidCiphertextBytes> ActiveUuidCiphertexts =>
        _activeMembers.Keys.ToHashSet();

    public IReadOnlySet<UuidCiphertextBytes> PendingUuidCiphertexts =>
        _pendingMembers.Keys.ToHashSet();

    private RelayGroupLedger(
        ChannelId channelId,
        PublicIdentityId relayIdentityId,
        EpochNumber initialEpoch,
        EncryptedFieldBytes encryptedTitle,
        EncryptedFieldBytes encryptedDisappearingTimer,
        ZkGroupPublicParams publicParams,
        Dictionary<UuidCiphertextBytes, RelayMemberEntry> activeMembers,
        Dictionary<UuidCiphertextBytes, RelayPendingMemberEntry> pendingMembers,
        DateTimeOffset lastUpdatedUtc,
        EncryptedFieldBytes? encryptedAvatar = null,
        EncryptedFieldBytes? encryptedDescription = null)
    {
        ChannelId = channelId;
        RelayIdentityId = relayIdentityId;
        CurrentEpoch = initialEpoch;
        EncryptedTitle = encryptedTitle;
        EncryptedDisappearingTimer = encryptedDisappearingTimer;
        EncryptedAvatar = encryptedAvatar;
        EncryptedDescription = encryptedDescription;
        PublicParams = publicParams;
        _activeMembers = activeMembers;
        _pendingMembers = pendingMembers;
        LastUpdatedUtc = lastUpdatedUtc;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static RelayGroupLedger Rehydrate(
        ChannelId channelId,
        PublicIdentityId relayIdentityId,
        EpochNumber epoch,
        EncryptedFieldBytes encryptedTitle,
        EncryptedFieldBytes encryptedDisappearingTimer,
        ZkGroupPublicParams publicParams,
        IEnumerable<RelayMemberEntry> activeMembers,
        IEnumerable<RelayPendingMemberEntry> pendingMembers,
        DateTimeOffset lastUpdatedUtc,
        EncryptedFieldBytes? encryptedAvatar = null,
        EncryptedFieldBytes? encryptedDescription = null)
    {
        if (!channelId.IsValid) throw new ArgumentException("ChannelId cannot be empty.", nameof(channelId));
        if (!relayIdentityId.IsValid) throw new ArgumentException("RelayIdentityId cannot be empty.", nameof(relayIdentityId));
        ArgumentNullException.ThrowIfNull(encryptedTitle);
        ArgumentNullException.ThrowIfNull(encryptedDisappearingTimer);
        ArgumentNullException.ThrowIfNull(publicParams);
        ArgumentNullException.ThrowIfNull(activeMembers);
        ArgumentNullException.ThrowIfNull(pendingMembers);

        var activeMap = new Dictionary<UuidCiphertextBytes, RelayMemberEntry>();
        foreach (var entry in activeMembers)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (!activeMap.TryAdd(entry.UuidCiphertext, entry))
            {
                throw new ArgumentException("Duplicate active member ciphertext in rehydrated ledger.", nameof(activeMembers));
            }
        }

        if (!activeMap.Values.Any(m => m.Role == ChannelRole.Admin))
        {
            throw new ArgumentException("Rehydrated ledger must contain at least one active admin.", nameof(activeMembers));
        }

        var pendingMap = new Dictionary<UuidCiphertextBytes, RelayPendingMemberEntry>();
        foreach (var entry in pendingMembers)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (activeMap.ContainsKey(entry.UuidCiphertext))
            {
                throw new ArgumentException("Member ciphertext cannot be both active and pending.", nameof(pendingMembers));
            }
            if (!pendingMap.TryAdd(entry.UuidCiphertext, entry))
            {
                throw new ArgumentException("Duplicate pending member ciphertext in rehydrated ledger.", nameof(pendingMembers));
            }
        }

        return new RelayGroupLedger(
            channelId,
            relayIdentityId,
            epoch,
            encryptedTitle,
            encryptedDisappearingTimer,
            publicParams,
            activeMap,
            pendingMap,
            lastUpdatedUtc,
            encryptedAvatar,
            encryptedDescription);
    }

    public static DomainResult<RelayGroupLedger> CreateGenesis(
        ChannelId channelId,
        PublicIdentityId relayIdentityId,
        EncryptedFieldBytes encryptedTitle,
        EncryptedFieldBytes encryptedDisappearingTimer,
        EncryptedFieldBytes? creatorEncryptedProfile,
        IReadOnlyList<(UuidCiphertextBytes InviteeCiphertext, ChannelRole Role)> initialPendingMembers,
        ZkGroupPublicParams publicParams,
        ZkPresentationBytes creatorPresentation,
        ServerSecretParamsBytes serverSecretParams,
        IZkGroupVerifier zkVerifier,
        IDateTimeProvider timeProvider,
        EncryptedFieldBytes? encryptedAvatar = null,
        EncryptedFieldBytes? encryptedDescription = null)
    {
        ArgumentNullException.ThrowIfNull(zkVerifier);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(initialPendingMembers);

        if (!channelId.IsValid)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError("INVALID_CHANNEL_ID", "ChannelId cannot be empty."));
        }

        if (encryptedTitle == null)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError("EMPTY_TITLE", "Group genesis encrypted title cannot be null."));
        }

        if (encryptedDisappearingTimer == null)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError("EMPTY_TIMER", "Group genesis encrypted disappearing timer cannot be null."));
        }

        if (publicParams == null || publicParams.Length == 0)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError("INVALID_PUBLIC_PARAMS", "Group public parameters cannot be empty."));
        }

        if (creatorPresentation == null)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError(DomainErrorCodes.InvalidZkProof, "Creator ZK presentation cannot be null."));
        }

        if (1 + initialPendingMembers.Count > GroupChannel.MaxGroupMembers)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError(
                "MAX_GROUP_CAPACITY_EXCEEDED",
                $"Group size cannot exceed {GroupChannel.MaxGroupMembers} members."));
        }

        var verification = zkVerifier.VerifyPresentation(creatorPresentation, serverSecretParams, publicParams, timeProvider.UtcNow);
        if (verification.IsFailure)
        {
            return DomainResult<RelayGroupLedger>.Failure(new DomainError(DomainErrorCodes.InvalidZkProof, "The creator ZK presentation is invalid for group genesis."));
        }

        var creatorAciCiphertext = verification.Value!;
        var now = timeProvider.UtcNow;

        var activeMap = new Dictionary<UuidCiphertextBytes, RelayMemberEntry>
        {
            [creatorAciCiphertext] = new RelayMemberEntry(
                creatorAciCiphertext,
                ChannelRole.Admin,
                EpochNumber.Genesis,
                now,
                creatorEncryptedProfile)
        };

        var pendingMap = new Dictionary<UuidCiphertextBytes, RelayPendingMemberEntry>();
        foreach (var (inviteeCiphertext, role) in initialPendingMembers)
        {
            if (inviteeCiphertext.Equals(creatorAciCiphertext))
            {
                return DomainResult<RelayGroupLedger>.Failure(new DomainError(
                    DomainErrorCodes.CreatorCannotBePending,
                    "The group creator cannot also appear in the initial pending member set."));
            }

            if (!pendingMap.TryAdd(
                    inviteeCiphertext,
                    new RelayPendingMemberEntry(inviteeCiphertext, role, creatorAciCiphertext, now)))
            {
                return DomainResult<RelayGroupLedger>.Failure(new DomainError(
                    "DUPLICATE_PENDING_MEMBER",
                    "Duplicate invitee ciphertext in initial pending member set."));
            }
        }

        var ledger = new RelayGroupLedger(
            channelId,
            relayIdentityId,
            EpochNumber.Genesis,
            encryptedTitle,
            encryptedDisappearingTimer,
            publicParams,
            activeMap,
            pendingMap,
            now,
            encryptedAvatar,
            encryptedDescription);

        return DomainResult<RelayGroupLedger>.Success(ledger);
    }

    public DomainResult<RelayAppliedMutation> CommitMutation(
        EpochNumber baseEpoch,
        RelayMutationDelta delta,
        ZkPresentationBytes presentation,
        ServerSecretParamsBytes serverSecretParams,
        IZkGroupVerifier zkVerifier,
        IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(delta);
        ArgumentNullException.ThrowIfNull(zkVerifier);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (baseEpoch != CurrentEpoch)
        {
            return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                DomainErrorCodes.EpochConflict,
                $"Base epoch {baseEpoch.Value} does not match ledger current epoch {CurrentEpoch.Value}. Rebase required."));
        }

        if (presentation == null)
        {
            return DomainResult<RelayAppliedMutation>.Failure(new DomainError(DomainErrorCodes.InvalidZkProof, "ZK presentation cannot be null."));
        }

        var verification = zkVerifier.VerifyPresentation(presentation, serverSecretParams, PublicParams, timeProvider.UtcNow);
        if (verification.IsFailure)
        {
            return DomainResult<RelayAppliedMutation>.Failure(new DomainError(DomainErrorCodes.InvalidZkProof, "The ZK presentation is invalid for this mutation."));
        }

        var presenter = verification.Value!;
        var nextEpoch = CurrentEpoch.Next();
        var now = timeProvider.UtcNow;

        UuidCiphertextBytes? targetCiphertext = null;
        ChannelRole? newRole = null;

        switch (delta)
        {
            case RelayMutationDelta.AddPending addPending:
                if (!IsActiveAdmin(presenter))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        DomainErrorCodes.UnauthorizedMutation,
                        "Only an admin of this group may add pending members."));
                }

                if (_activeMembers.ContainsKey(addPending.TargetCiphertext) || _pendingMembers.ContainsKey(addPending.TargetCiphertext))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        "MEMBER_ALREADY_EXISTS",
                        "Target member is already active or pending in this group."));
                }

                if (_activeMembers.Count + _pendingMembers.Count >= GroupChannel.MaxGroupMembers)
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        "MAX_GROUP_CAPACITY_EXCEEDED",
                        $"Group size cannot exceed {GroupChannel.MaxGroupMembers} members."));
                }

                _pendingMembers[addPending.TargetCiphertext] = new RelayPendingMemberEntry(
                    addPending.TargetCiphertext,
                    addPending.Role,
                    presenter,
                    now);
                targetCiphertext = addPending.TargetCiphertext;
                newRole = addPending.Role;
                break;

            case RelayMutationDelta.PromotePending promotePending:
                if (!_pendingMembers.TryGetValue(presenter, out var pendingEntry))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        DomainErrorCodes.UnauthorizedMutation,
                        "Only a pending member of this group may promote themselves."));
                }

                _pendingMembers.Remove(presenter);
                _activeMembers[presenter] = new RelayMemberEntry(
                    presenter,
                    pendingEntry.Role,
                    nextEpoch,
                    now,
                    promotePending.EncryptedProfileCredential);
                targetCiphertext = presenter;
                newRole = pendingEntry.Role;
                break;

            case RelayMutationDelta.DeletePending deletePending:
                if (!_pendingMembers.ContainsKey(deletePending.TargetCiphertext))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        "MEMBER_NOT_FOUND",
                        "Target pending member does not exist in this group."));
                }

                if (!deletePending.TargetCiphertext.Equals(presenter) && !IsActiveAdmin(presenter))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        DomainErrorCodes.UnauthorizedMutation,
                        "Only the pending member themselves or an admin may remove a pending member."));
                }

                _pendingMembers.Remove(deletePending.TargetCiphertext);
                targetCiphertext = deletePending.TargetCiphertext;
                break;

            case RelayMutationDelta.DeleteMember deleteMember:
                if (!_activeMembers.TryGetValue(deleteMember.TargetCiphertext, out var victim))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        "MEMBER_NOT_FOUND",
                        "Target active member does not exist in this group."));
                }

                if (!deleteMember.TargetCiphertext.Equals(presenter) && !IsActiveAdmin(presenter))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        DomainErrorCodes.UnauthorizedMutation,
                        "Only the member themselves or an admin may remove an active member."));
                }

                if (victim.Role == ChannelRole.Admin && CountActiveAdmins() <= 1)
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        "CANNOT_REMOVE_LAST_ADMIN",
                        "Cannot remove the last remaining active admin from the group."));
                }

                _activeMembers.Remove(deleteMember.TargetCiphertext);
                targetCiphertext = deleteMember.TargetCiphertext;
                break;

            case RelayMutationDelta.ModifyRole modifyRole:
                if (!IsActiveAdmin(presenter))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        DomainErrorCodes.UnauthorizedMutation,
                        "Only an admin of this group may modify member roles."));
                }

                if (!_activeMembers.TryGetValue(modifyRole.TargetCiphertext, out var targetMember))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        "MEMBER_NOT_ACTIVE",
                        "Only active members can have their role changed."));
                }

                if (targetMember.Role == ChannelRole.Admin && modifyRole.NewRole != ChannelRole.Admin && CountActiveAdmins() <= 1)
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        "LAST_ADMIN_CANNOT_BE_DEMOTED",
                        "Cannot demote the last remaining active admin in the group."));
                }

                _activeMembers[modifyRole.TargetCiphertext] = targetMember with { Role = modifyRole.NewRole };
                targetCiphertext = modifyRole.TargetCiphertext;
                newRole = modifyRole.NewRole;
                break;

            case RelayMutationDelta.SetTitle setTitle:
                if (!IsActiveAdmin(presenter))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        DomainErrorCodes.UnauthorizedMutation,
                        "Only an admin of this group may modify the group title."));
                }

                EncryptedTitle = setTitle.EncryptedTitle;
                break;

            case RelayMutationDelta.SetDisappearingTimer setTimer:
                if (!IsActiveAdmin(presenter))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        DomainErrorCodes.UnauthorizedMutation,
                        "Only an admin of this group may modify the disappearing message timer."));
                }

                EncryptedDisappearingTimer = setTimer.EncryptedDisappearingTimer;
                break;

            case RelayMutationDelta.SetOwnProfileCredential setProfile:
                if (!_activeMembers.TryGetValue(presenter, out var ownEntry))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        DomainErrorCodes.UnauthorizedMutation,
                        "Only an active member of this group may update their member profile."));
                }

                _activeMembers[presenter] = ownEntry with { EncryptedProfileCredential = setProfile.EncryptedProfileCredential };
                targetCiphertext = presenter;
                break;

            case RelayMutationDelta.SetAvatar setAvatar:
                if (!IsActiveAdmin(presenter))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        DomainErrorCodes.UnauthorizedMutation,
                        "Only an admin of this group may modify the group avatar."));
                }

                EncryptedAvatar = setAvatar.EncryptedAvatar;
                break;

            case RelayMutationDelta.SetDescription setDescription:
                if (!IsActiveAdmin(presenter))
                {
                    return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                        DomainErrorCodes.UnauthorizedMutation,
                        "Only an admin of this group may modify the group description."));
                }

                EncryptedDescription = setDescription.EncryptedDescription;
                break;

            default:
                return DomainResult<RelayAppliedMutation>.Failure(new DomainError(
                    "UNKNOWN_MUTATION_KIND",
                    $"Unsupported mutation delta '{delta.GetType().Name}'."));
        }

        CurrentEpoch = nextEpoch;
        LastUpdatedUtc = now;

        AddDomainEvent(new EpochCommittedEvent(ChannelId, CurrentEpoch, LastUpdatedUtc));

        return DomainResult<RelayAppliedMutation>.Success(new RelayAppliedMutation(
            delta.Kind,
            baseEpoch,
            nextEpoch,
            presenter,
            targetCiphertext,
            newRole));
    }

    public DomainResult VerifyDispatchAccess(
        ZkPresentationBytes presentation,
        ServerSecretParamsBytes serverSecretParams,
        IZkGroupVerifier zkVerifier,
        IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(zkVerifier);
        if (presentation == null)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.InvalidZkProof, "ZK presentation cannot be null."));
        }

        var verification = zkVerifier.VerifyPresentation(presentation, serverSecretParams, PublicParams, timeProvider.UtcNow);
        if (verification.IsFailure)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.InvalidZkProof, "The ZK presentation is invalid for group message dispatch."));
        }

        if (!_activeMembers.ContainsKey(verification.Value!))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_DISPATCH", "Only an active member of this group may dispatch messages."));
        }

        return DomainResult.Success();
    }

    public DomainResult VerifyReadAccess(
        ZkPresentationBytes presentation,
        ServerSecretParamsBytes serverSecretParams,
        IZkGroupVerifier zkVerifier,
        IDateTimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(zkVerifier);
        if (presentation == null)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.InvalidZkProof, "ZK presentation cannot be null."));
        }

        var verification = zkVerifier.VerifyPresentation(presentation, serverSecretParams, PublicParams, timeProvider.UtcNow);
        if (verification.IsFailure)
        {
            return DomainResult.Failure(new DomainError(DomainErrorCodes.InvalidZkProof, "The ZK presentation is invalid for group state read."));
        }

        var presenterAciCiphertext = verification.Value!;
        if (!_activeMembers.ContainsKey(presenterAciCiphertext) && !_pendingMembers.ContainsKey(presenterAciCiphertext))
        {
            return DomainResult.Failure(new DomainError("UNAUTHORIZED_READ", "Only an active or pending member of this group may read group state."));
        }

        return DomainResult.Success();
    }

    private bool IsActiveAdmin(UuidCiphertextBytes ciphertext) =>
        _activeMembers.TryGetValue(ciphertext, out var entry) && entry.Role == ChannelRole.Admin;

    private int CountActiveAdmins() =>
        _activeMembers.Values.Count(m => m.Role == ChannelRole.Admin);
}
