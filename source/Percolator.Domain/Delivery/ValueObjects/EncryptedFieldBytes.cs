using System.Security.Cryptography;

namespace Percolator.Domain.Delivery.ValueObjects;

/// <summary>
/// Opaque encrypted field payload stored on the blind relay ledger (title, disappearing timer,
/// or per-member profile credential).
/// </summary>
public sealed class EncryptedFieldBytes : IEquatable<EncryptedFieldBytes>
{
    private readonly byte[] _bytes;

    private EncryptedFieldBytes(byte[] bytes)
    {
        _bytes = bytes;
    }

    public int Length => _bytes.Length;
    public ReadOnlySpan<byte> Span => _bytes;

    public static EncryptedFieldBytes FromSpan(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            throw new ArgumentException("Encrypted field bytes cannot be empty.", nameof(bytes));
        }

        return new EncryptedFieldBytes(bytes.ToArray());
    }

    public bool Equals(EncryptedFieldBytes? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return CryptographicOperations.FixedTimeEquals(_bytes, other._bytes);
    }

    public override bool Equals(object? obj) => Equals(obj as EncryptedFieldBytes);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(_bytes);
        return hash.ToHashCode();
    }
}
