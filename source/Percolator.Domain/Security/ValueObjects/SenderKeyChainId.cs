namespace Percolator.Domain.Security.ValueObjects;

/// <summary>
/// Identifies a sender-key chain within a group. Enforces Signal's 31-bit non-zero chain ID invariant
/// so no naked <c>uint</c> appears in domain signatures.
/// </summary>
public readonly record struct SenderKeyChainId
{
    public const uint MaxValue = 0x7FFFFFFF;

    public uint Value { get; }

    public SenderKeyChainId(uint value)
    {
        if (value == 0 || value > MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Sender key chain ID must be a non-zero 31-bit value.");
        }

        Value = value;
    }

    public override string ToString() => Value.ToString();
}
