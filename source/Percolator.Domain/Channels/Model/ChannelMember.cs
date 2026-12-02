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

    public bool IsActive => State is MembershipState.Active;
    public bool IsInvited => State is MembershipState.Invited;

    public ChannelMember(PublicIdentityId id, ChannelRole role, MembershipState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Id = id;
        Role = role;
        State = state;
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
        return DomainResult.Success();
    }

    internal DomainResult MarkDeclined(DateTimeOffset declinedAtUtc)
    {
        if (State is not MembershipState.Invited)
        {
            return InvalidTransition(nameof(MarkDeclined));
        }

        State = new MembershipState.Declined(declinedAtUtc);
        return DomainResult.Success();
    }

    internal DomainResult MarkExpired(DateTimeOffset expiredAtUtc)
    {
        if (State is not MembershipState.Invited)
        {
            return InvalidTransition(nameof(MarkExpired));
        }

        State = new MembershipState.Expired(expiredAtUtc);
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

    private DomainResult InvalidTransition(string transition)
    {
        return DomainResult.Failure(new DomainError(
            "INVALID_MEMBERSHIP_TRANSITION",
            $"Cannot perform '{transition}' on member {Id} while in state {State.GetType().Name}."));
    }
}
