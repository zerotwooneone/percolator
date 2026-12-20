using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Domain.Channels.Model;

/// <summary>
/// A member of a group channel with an explicit membership lifecycle.
/// Instances are constructed with full state fidelity for rehydration; all lifecycle
/// transitions are guarded and may only be driven by <see cref="GroupChannel"/>.
/// </summary>
public sealed class ChannelMember : IEntity<PublicIdentityId>
{
    public PublicIdentityId Id { get; }
    public ChannelRole Role { get; private set; }
    public MembershipState State { get; private set; }
    public GroupMemberProfileCredential? ProfileCredential { get; private set; }

    public bool IsActive => State is MembershipState.Active;
    public bool IsInvited => State is MembershipState.Invited;

    public ChannelMember(
        PublicIdentityId id,
        ChannelRole role,
        MembershipState state,
        GroupMemberProfileCredential? profileCredential = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (profileCredential is not null && state is not MembershipState.Active)
        {
            throw new ArgumentException("Only active members may carry a profile credential.", nameof(profileCredential));
        }

        Id = id;
        Role = role;
        State = state;
        ProfileCredential = profileCredential;
    }

    internal DomainResult Activate(EpochNumber epoch, DateTimeOffset activatedAtUtc)
    {
        if (State is not MembershipState.Invited)
        {
            return InvalidTransition(nameof(Activate));
        }

        State = new MembershipState.Active(epoch, activatedAtUtc);
        return DomainResult.Success();
    }

    internal DomainResult MarkInvited(PublicIdentityId invitedBy, DateTimeOffset invitedAtUtc)
    {
        if (State is not (MembershipState.Declined or MembershipState.Expired))
        {
            return InvalidTransition(nameof(MarkInvited));
        }

        State = new MembershipState.Invited(invitedBy, invitedAtUtc);
        if (ProfileCredential is not null)
        {
            ProfileCredential.Zeroize();
        }

        ProfileCredential = null;
        return DomainResult.Success();
    }

    internal DomainResult MarkDeclined(DateTimeOffset declinedAtUtc)
    {
        if (State is not MembershipState.Invited)
        {
            return InvalidTransition(nameof(MarkDeclined));
        }

        State = new MembershipState.Declined(declinedAtUtc);
        if (ProfileCredential is not null)
        {
            ProfileCredential.Zeroize();
        }

        ProfileCredential = null;
        return DomainResult.Success();
    }

    internal DomainResult MarkExpired(DateTimeOffset expiredAtUtc)
    {
        if (State is not MembershipState.Invited)
        {
            return InvalidTransition(nameof(MarkExpired));
        }

        State = new MembershipState.Expired(expiredAtUtc);
        if (ProfileCredential is not null)
        {
            ProfileCredential.Zeroize();
        }

        ProfileCredential = null;
        return DomainResult.Success();
    }

    internal DomainResult ChangeRole(ChannelRole newRole)
    {
        if (State is not (MembershipState.Active or MembershipState.Invited))
        {
            return InvalidTransition(nameof(ChangeRole));
        }

        Role = newRole;
        return DomainResult.Success();
    }

    internal DomainResult SetProfileCredential(GroupMemberProfileCredential? credential)
    {
        if (!IsActive)
        {
            return InvalidTransition(nameof(SetProfileCredential));
        }

        if (ProfileCredential is not null && !ReferenceEquals(ProfileCredential, credential))
        {
            ProfileCredential.Zeroize();
        }

        ProfileCredential = credential;
        return DomainResult.Success();
    }

    private DomainResult InvalidTransition(string transition)
    {
        return DomainResult.Failure(new DomainError(
            "INVALID_MEMBERSHIP_TRANSITION",
            $"Cannot perform '{transition}' on member {Id} while in state {State.GetType().Name}."));
    }
}
