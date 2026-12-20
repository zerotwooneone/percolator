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
}

public sealed record RelayAppliedMutation(
    GroupLedgerMutationKind Kind,
    EpochNumber BaseEpoch,
    EpochNumber NewEpoch,
    UuidCiphertextBytes ActorCiphertext,
    UuidCiphertextBytes? TargetCiphertext = null,
    ChannelRole? NewRole = null);
