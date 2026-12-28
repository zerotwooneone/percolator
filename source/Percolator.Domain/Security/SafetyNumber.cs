using Percolator.Domain.Common;

namespace Percolator.Domain.Security;

/// <summary>
/// Immutable value object for a Signal v2 safety number: exactly 60 decimal digits
/// produced by <see cref="SafetyNumberGenerator.Compute60DigitFingerprint"/>.
/// Display formatting (5-digit groups, 3 lines) stays outside this type — see
/// <see cref="SafetyNumberGenerator.FormatSafetyNumberBlocks"/>.
/// </summary>
public sealed record SafetyNumber
{
    public const int DigitCount = 60;

    public string Value { get; }

    private SafetyNumber(string value)
    {
        Value = value;
    }

    public static DomainResult<SafetyNumber> Create(string? raw)
    {
        if (raw is null || raw.Length != DigitCount || !raw.All(char.IsDigit))
        {
            return DomainResult<SafetyNumber>.Failure(new DomainError(
                "INVALID_SAFETY_NUMBER", $"Safety number must be exactly {DigitCount} digits."));
        }

        return DomainResult<SafetyNumber>.Success(new SafetyNumber(raw));
    }

    /// <summary>Wraps generator output — the algorithm guarantees the digit invariant.</summary>
    internal static SafetyNumber FromDigits(string digits) => new(digits);

    public override string ToString() => Value;
}
