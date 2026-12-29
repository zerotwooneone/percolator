namespace Percolator.Relay.Domain;

/// <summary>
/// A registration moderation decision. Listing pending registrations is
/// unrepresentable at the decide-call boundary by construction (§2.1).
/// </summary>
internal enum ModerationDecision
{
    Approve,
    Reject,
    Block,
}
