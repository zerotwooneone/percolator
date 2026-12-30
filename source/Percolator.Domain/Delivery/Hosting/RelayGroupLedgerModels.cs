using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;

namespace Percolator.Domain.Delivery.Hosting;

public sealed record RelayMemberEntry(
    UuidCiphertextBytes UuidCiphertext,
    ChannelRole Role,
    EpochNumber JoinedAtEpoch,
    DateTimeOffset JoinedAtUtc,
    EncryptedFieldBytes? EncryptedProfileCredential);

public sealed record RelayPendingMemberEntry(
    UuidCiphertextBytes UuidCiphertext,
    ChannelRole Role,
    UuidCiphertextBytes AddedByCiphertext,
    DateTimeOffset InvitedAtUtc);

public abstract record RelayMutationDelta(GroupLedgerMutationKind Kind)
{
    public sealed record AddPending(UuidCiphertextBytes TargetCiphertext, ChannelRole Role)
        : RelayMutationDelta(GroupLedgerMutationKind.AddPending);

    public sealed record PromotePending(EncryptedFieldBytes? EncryptedProfileCredential)
        : RelayMutationDelta(GroupLedgerMutationKind.PromotePending);

    public sealed record DeletePending(UuidCiphertextBytes TargetCiphertext)
        : RelayMutationDelta(GroupLedgerMutationKind.DeletePending);

    public sealed record DeleteMember(UuidCiphertextBytes TargetCiphertext)
        : RelayMutationDelta(GroupLedgerMutationKind.DeleteMember);

    public sealed record ModifyRole(UuidCiphertextBytes TargetCiphertext, ChannelRole NewRole)
        : RelayMutationDelta(GroupLedgerMutationKind.ModifyRole);

    public sealed record SetTitle(EncryptedFieldBytes EncryptedTitle)
        : RelayMutationDelta(GroupLedgerMutationKind.ModifyTitle);

    public sealed record SetDisappearingTimer(EncryptedFieldBytes EncryptedDisappearingTimer)
        : RelayMutationDelta(GroupLedgerMutationKind.ModifyTimer);

    public sealed record SetOwnProfileCredential(EncryptedFieldBytes? EncryptedProfileCredential)
        : RelayMutationDelta(GroupLedgerMutationKind.ModifyMemberProfile);

    /// <summary>
    /// Sets or clears the group's encrypted avatar blob reference (Signal GV2 group profile).
    /// <c>null</c> clears the avatar back to the identicon fallback.
    /// </summary>
    public sealed record SetAvatar(EncryptedFieldBytes? EncryptedAvatar)
        : RelayMutationDelta(GroupLedgerMutationKind.ModifyAvatar);

    /// <summary>
    /// Sets or clears the group's encrypted description (Signal GV2 group profile).
    /// <c>null</c> clears the description.
    /// </summary>
    public sealed record SetDescription(EncryptedFieldBytes? EncryptedDescription)
        : RelayMutationDelta(GroupLedgerMutationKind.ModifyDescription);
}

public sealed record RelayAppliedMutation(
    GroupLedgerMutationKind Kind,
    EpochNumber BaseEpoch,
    EpochNumber NewEpoch,
    UuidCiphertextBytes ActorCiphertext,
    UuidCiphertextBytes? TargetCiphertext = null,
    ChannelRole? NewRole = null);
