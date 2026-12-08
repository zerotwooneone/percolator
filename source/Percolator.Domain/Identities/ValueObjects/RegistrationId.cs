using System.Security.Cryptography;

namespace Percolator.Domain.Identities.ValueObjects;

/// <summary>
/// Signal-exact 14-bit registration ID (1..16383) generated per device at link time.
/// The relay uses it to detect stale device registrations (MismatchedDevices.StaleDevices).
/// </summary>
public readonly record struct RegistrationId(uint Value) : IEquatable<RegistrationId>
{
    public const uint MinValue = 1;
    public const uint MaxValue = 16383;

    public bool IsValid => Value is >= MinValue and <= MaxValue;

    /// <summary>
    /// Generates a fresh CSPRNG registration ID uniformly distributed in 1..16383.
    /// </summary>
    public static RegistrationId GenerateRandom()
    {
        var value = (uint)RandomNumberGenerator.GetInt32((int)MinValue, (int)MaxValue + 1);
        return new RegistrationId(value);
    }

    public override string ToString() => Value.ToString();
}
