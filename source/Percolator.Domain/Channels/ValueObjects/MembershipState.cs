using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Channels.ValueObjects;

/// <summary>
/// Closed discriminated union representing the lifecycle of a group membership.
/// <c>InvitedBy</c> only exists while <see cref="Invited"/> and <c>JoinedAtEpoch</c> only exists while <see cref="Active"/>,
/// aligning with Signal's Private Group System (Groups V2) pending-member semantics.
/// </summary>
public abstract record MembershipState
{
    private MembershipState() { }

    public sealed record Invited(PublicIdentityId InvitedBy, DateTimeOffset InvitedAtUtc) : MembershipState;
    public sealed record Active(EpochNumber JoinedAtEpoch, DateTimeOffset JoinedAtUtc) : MembershipState;
    public sealed record Declined(DateTimeOffset DeclinedAtUtc) : MembershipState;
    public sealed record Expired(DateTimeOffset ExpiredAtUtc) : MembershipState;
}
