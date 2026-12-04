namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Membership class asserted by a zero-knowledge group presentation. The class byte is
/// bound into the presentation signature transcript so a presenter cannot restate it
/// after generation, and the relay-side verifier enforces it against the declared
/// mutation kind: admin mutations require <see cref="Admin"/>, pending-member
/// self-service mutations require <see cref="PendingMember"/> (session-flow §6.1).
/// </summary>
public enum ZkProofClass : byte
{
    Admin = 1,
    ActiveMember = 2,
    PendingMember = 3
}
