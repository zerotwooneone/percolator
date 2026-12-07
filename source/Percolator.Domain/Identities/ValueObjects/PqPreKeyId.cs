namespace Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// Identifies a post-quantum (ML-KEM-1024) prekey for a device. Covers both one-time
/// (<c>PQOPK</c>) and last-resort signed (<c>PQSPK</c>) keys, which share one monotonically
/// increasing id sequence so an id never collides across the two tables; <c>0</c> is invalid.
/// </summary>
public readonly record struct PqPreKeyId(uint Value) : IEquatable<PqPreKeyId>
{
    public static PqPreKeyId First => new(1);
    public static PqPreKeyId None => new(0);

    public bool IsValid => Value > 0;

    public override string ToString() => Value.ToString();
}
